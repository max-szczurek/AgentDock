#!/usr/bin/env python3
"""Verify managed Bedrock and private S3 isolation with synthetic, disposable fixtures."""

import argparse
import concurrent.futures
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time
import uuid

REGION = os.environ.get("AWS_REGION", "us-east-1")
BEDROCK = "bedrock-agent"


class AwsError(RuntimeError):
    pass


def aws(service, action, *args, payload=None, session=None, anonymous=False):
    command = ["aws", "--no-cli-pager", "--region", REGION, "--output", "json"]
    if anonymous:
        command.append("--no-sign-request")
    command += [service, action, *args]
    if payload is not None:
        command += ["--cli-input-json", json.dumps(payload)]
    env = os.environ.copy()
    if session:
        env.update(AWS_ACCESS_KEY_ID=session["AccessKeyId"],
                   AWS_SECRET_ACCESS_KEY=session["SecretAccessKey"],
                   AWS_SESSION_TOKEN=session["SessionToken"])
        env.pop("AWS_PROFILE", None)
    result = subprocess.run(command, env=env, capture_output=True, text=True, timeout=45)
    if result.returncode:
        raise AwsError(result.stderr.strip())
    return json.loads(result.stdout or "null")


def policy(*statements):
    return {"Version": "2012-10-17", "Statement": list(statements)}


def wait_for(read, target, pending, seconds=360):
    deadline = time.monotonic() + seconds
    while True:
        state = read()
        if state == target:
            return
        if state not in pending or time.monotonic() >= deadline:
            raise RuntimeError(f"Expected {target}, got {state}")
        time.sleep(5)


def absent(read):
    try:
        return read()
    except AwsError as error:
        if "ResourceNotFoundException" not in str(error):
            raise
        return "ABSENT"


def denied(operation):
    try:
        operation()
    except AwsError as error:
        if "AccessDenied" in str(error) or "Forbidden" in str(error):
            return
        raise
    raise AssertionError("An unauthorized request succeeded")


def main(bucket, storage_only):
    identity = aws("sts", "get-caller-identity")
    account = identity["Account"]
    assert bucket == f"blabbo-knowledge-{account}-{REGION}-an", "Expected the Blabbo knowledge bucket"
    lock = aws("s3api", "get-public-access-block", "--bucket", bucket)["PublicAccessBlockConfiguration"]
    assert len(lock) == 4 and all(lock.values())
    assert not aws("s3api", "get-bucket-policy-status", "--bucket", bucket)["PolicyStatus"]["IsPublic"]
    caller_name = identity["Arn"].split(":assumed-role/")[1].split("/")[0]
    caller = aws("iam", "get-role", "--role-name", caller_name)["Role"]["Arn"]
    kb_arn = f"arn:aws:bedrock:{REGION}:{account}:knowledge-base/"
    bucket_arn = f"arn:aws:s3:::{bucket}"
    run = f"blabbo-s3test-{uuid.uuid4().hex[:10]}"
    bases, roles, objects = [], [], []
    trust_caller = {"Effect": "Allow", "Principal": {"AWS": caller}, "Action": "sts:AssumeRole"}

    def role(suffix, trust, grants):
        name = run + "-" + suffix
        result = aws("iam", "create-role", "--role-name", name,
                     "--assume-role-policy-document", json.dumps(trust))["Role"]["Arn"]
        roles.append(name)
        print(f"Created IAM role {name}", flush=True)
        aws("iam", "put-role-policy", "--role-name", name, "--policy-name", "FixtureScope",
            "--policy-document", json.dumps(grants))
        return result

    def assume(arn, scope=None):
        payload = {"RoleArn": arn, "RoleSessionName": "blabbo-isolation-test", "DurationSeconds": 900}
        if scope:
            payload["Policy"] = json.dumps(scope)
        return aws("sts", "assume-role", payload=payload)["Credentials"]

    def kb_keys(kb):
        return ("--knowledge-base-id", kb)

    def source_keys(kb, source):
        return (*kb_keys(kb), "--data-source-id", source)

    def kb_state(kb):
        return aws(BEDROCK, "get-knowledge-base", *kb_keys(kb))["knowledgeBase"]["status"]

    def store(prefix, marker, directory):
        key = prefix + "guide.txt"
        path = directory / "guide.txt"
        path.write_text(f"The verification phrase for the shipment policy is {marker}.\n")
        aws("s3api", "put-object", "--bucket", bucket, "--key", key, "--body", str(path))
        objects.append(key)

    def ingest(kb, prefix):
        config = {"type": "S3", "version": "1",
                  "connectionConfiguration": {"bucketName": bucket, "bucketOwnerAccountId": account},
                  "filterConfiguration": {"inclusionPrefixes": [prefix]}}
        result = aws(BEDROCK, "create-data-source", payload={
            "knowledgeBaseId": kb, "name": prefix.rstrip("/").split("/")[-1], "dataDeletionPolicy": "DELETE",
            "dataSourceConfiguration": {"type": "MANAGED_KNOWLEDGE_BASE_CONNECTOR",
                "managedKnowledgeBaseConnectorConfiguration": {"connectorParameters": config}},
        })["dataSource"]
        keys = source_keys(kb, result["dataSourceId"])
        wait_for(lambda: aws(BEDROCK, "get-data-source", *keys)["dataSource"]["status"],
                 "AVAILABLE", {"CREATING"})
        job = aws(BEDROCK, "start-ingestion-job", *keys)["ingestionJob"]["ingestionJobId"]
        return (*keys, "--ingestion-job-id", job)

    def read_job_state(keys):
        state = aws(BEDROCK, "get-ingestion-job", *keys)["ingestionJob"]["status"]
        return "TERMINAL" if state in {"STOPPED", "COMPLETE", "FAILED"} else state

    def verify_job(keys):
        def read():
            return aws(BEDROCK, "get-ingestion-job", *keys)["ingestionJob"]
        wait_for(lambda: read()["status"], "COMPLETE", {"STARTING", "IN_PROGRESS"})
        stats = read()["statistics"]
        assert stats["numberOfNewDocumentsIndexed"] == 1 and stats["numberOfDocumentsFailed"] == 0, stats

    try:
        libraries = [("owner-a-support", ("returns", "shipping")),
                     ("owner-a-private", ("internal",)), ("owner-b", ("billing",))]
        library_roles = []
        for label, sources in libraries:
            prefix = f"{run}/{label}/"
            # The CLI's own principal is trusted in fixtures only, to exercise negative S3 checks.
            arn = role(label, policy(trust_caller, {
                "Effect": "Allow", "Principal": {"Service": "bedrock.amazonaws.com"},
                "Action": "sts:AssumeRole", "Condition": {
                    "StringEquals": {"aws:SourceAccount": account}, "ArnLike": {"aws:SourceArn": kb_arn + "*"}
                }}), policy(
                {"Effect": "Allow", "Action": "s3:ListBucket", "Resource": bucket_arn,
                 "Condition": {"StringLike": {"s3:prefix": [prefix, prefix + "*"]}}},
                {"Effect": "Allow", "Action": "s3:GetObject", "Resource": f"{bucket_arn}/{prefix}*"}))
            library_roles.append(arn)
        time.sleep(12)
        if not storage_only:
            for (label, _), arn in zip(libraries, library_roles):
                kb = aws(BEDROCK, "create-knowledge-base", payload={
                    "name": run + "-" + label, "roleArn": arn,
                    "knowledgeBaseConfiguration": {"type": "MANAGED",
                        "managedKnowledgeBaseConfiguration": {"embeddingModelType": "MANAGED"}}
                })["knowledgeBase"]["knowledgeBaseId"]
                bases.append(kb)
                print(f"Created Bedrock fixture {label}: {kb}", flush=True)
        markers = ["MIST-IBIS-449", "MAPLE-TERN-836", "CORAL-OTTER-542", "SLATE-WREN-751"]
        with tempfile.TemporaryDirectory() as temp:
            directory = Path(temp)
            for index, (label, source_names) in enumerate(libraries):
                if not storage_only:
                    wait_for(lambda: kb_state(bases[index]), "ACTIVE", {"CREATING"})
                for name in source_names:
                    prefix = f"{run}/{label}/{name}/"
                    store(prefix, markers[len(objects)], directory)
                    if not storage_only:
                        keys = ingest(bases[index], prefix)
                        verify_job(keys)
            if not storage_only:
                print("Four sources indexed successfully, including two sources in the same library.", flush=True)

            target = str(directory / "read.txt")
            for index, arn in enumerate(library_roles):
                session = assume(arn)
                own = objects[(0, 2, 3)[index]]
                for key in objects:
                    def read_object():
                        return aws("s3api", "get-object", "--bucket", bucket, "--key", key, target, session=session)
                    if key.startswith(own.rsplit("/", 2)[0] + "/"):
                        assert read_object()["ServerSideEncryption"] == "AES256"
                    else:
                        denied(read_object)
            denied(lambda: aws("s3api", "get-object", "--bucket", bucket,
                               "--key", objects[0], target, anonymous=True))
            print("13 S3 checks passed, including cross-library and anonymous access denials.", flush=True)

        if storage_only:
            return

        retrieve = role("retrieve", policy(trust_caller), policy({
            "Effect": "Allow", "Action": "bedrock:Retrieve", "Resource": [kb_arn + kb for kb in bases]}))
        time.sleep(10)
        def check(index):
            session = assume(retrieve, policy({
                "Effect": "Allow", "Action": "bedrock:Retrieve", "Resource": kb_arn + bases[index]}))
            for target, kb in enumerate(bases):
                def search():
                    return aws("bedrock-agent-runtime", "retrieve", session=session, payload={
                        "knowledgeBaseId": kb, "retrievalQuery": {"text": "What is the shipment policy verification phrase?"},
                        "retrievalConfiguration": {"managedSearchConfiguration": {
                            "numberOfResults": 10, "rerankingModelType": "NONE"}}
                    })["retrievalResults"]
                if index != target:
                    denied(search)
                    continue
                hits = search()
                expected = ((0, 1), (2,), (3,))[index]
                assert {i for i, marker in enumerate(markers)
                        if any(marker in h["content"]["text"] for h in hits)} == set(expected), hits
                expected_uris = {f"s3://{bucket}/{objects[i]}" for i in expected}
                assert {h["location"]["s3Location"]["uri"] for h in hits} == expected_uris, hits
        with concurrent.futures.ThreadPoolExecutor(max_workers=3) as pool:
            list(pool.map(check, range(3)))
        print("Nine live Bedrock retrieval checks passed, including six IAM denials.", flush=True)
    finally:
        errors = []
        def cleanup(operation):
            try:
                operation()
            except Exception as error:
                errors.append(error)

        def delete_base(kb):
            current = absent(lambda: kb_state(kb))
            if current == "ABSENT":
                return
            if current != "DELETING":
                sources = aws(BEDROCK, "list-data-sources", *kb_keys(kb))["dataSourceSummaries"]
                for source in sources:
                    keys = source_keys(kb, source["dataSourceId"])
                    jobs = aws(BEDROCK, "list-ingestion-jobs", *keys)["ingestionJobSummaries"]
                    for job in jobs:
                        if job["status"] not in {"STARTING", "IN_PROGRESS", "STOPPING"}:
                            continue
                        job_keys = (*keys, "--ingestion-job-id", job["ingestionJobId"])
                        if job["status"] != "STOPPING":
                            aws(BEDROCK, "stop-ingestion-job", *job_keys)
                        wait_for(lambda: read_job_state(job_keys), "TERMINAL", {"STARTING", "IN_PROGRESS", "STOPPING"})
                    if source["status"] != "DELETING":
                        aws(BEDROCK, "delete-data-source", *keys)
                    wait_for(lambda: absent(lambda: aws(BEDROCK, "get-data-source", *keys)["dataSource"]["status"]),
                             "ABSENT", {"DELETING", "AVAILABLE"}, seconds=600)
                aws(BEDROCK, "delete-knowledge-base", *kb_keys(kb))
            wait_for(lambda: absent(lambda: kb_state(kb)), "ABSENT",
                     {"ACTIVE", "DELETING", "FAILED"}, seconds=1200)
        for kb in bases:
            cleanup(lambda: delete_base(kb))
        for key in objects:
            cleanup(lambda: aws("s3api", "delete-object", "--bucket", bucket, "--key", key))
        if not errors:
            for name in reversed(roles):
                cleanup(lambda: aws("iam", "delete-role-policy", "--role-name", name, "--policy-name", "FixtureScope"))
                cleanup(lambda: aws("iam", "delete-role", "--role-name", name))
        if errors:
            raise RuntimeError(f"Fixture cleanup requires attention for {run}: {errors}")
        print(f"Removed test knowledge bases, roles, and documents ({run}).", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bucket")
    parser.add_argument("--storage-only", action="store_true")
    args = parser.parse_args()
    main(args.bucket, args.storage_only)
