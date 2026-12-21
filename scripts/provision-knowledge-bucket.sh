#!/usr/bin/env bash
set -euo pipefail

region=${1:-us-east-1}
account=$(aws sts get-caller-identity --query Account --output text)
bucket="blabbo-knowledge-${account}-${region}-an"
configuration=()
if [[ "$region" != "us-east-1" ]]; then
    configuration=(--create-bucket-configuration "LocationConstraint=$region")
fi

# Account-regional buckets return BucketAlreadyOwnedByYou on repeat creation.
aws s3api create-bucket --bucket "$bucket" --region "$region"     --bucket-namespace account-regional --object-ownership BucketOwnerEnforced "${configuration[@]}" >/dev/null

aws s3api put-public-access-block --bucket "$bucket" --region "$region" \
    --expected-bucket-owner "$account" \
    --public-access-block-configuration BlockPublicAcls=true,IgnorePublicAcls=true,BlockPublicPolicy=true,RestrictPublicBuckets=true
aws s3api put-bucket-encryption --bucket "$bucket" --region "$region" \
    --expected-bucket-owner "$account" \
    --server-side-encryption-configuration '{"Rules":[{"ApplyServerSideEncryptionByDefault":{"SSEAlgorithm":"AES256"}}]}'
aws s3api put-bucket-policy --bucket "$bucket" --region "$region" \
    --expected-bucket-owner "$account" \
    --policy "$(jq -cn --arg arn "arn:aws:s3:::$bucket" '{
        Version: "2012-10-17",
        Statement: [{
            Sid: "DenyInsecureTransport", Effect: "Deny", Principal: "*", Action: "s3:*",
            Resource: [$arn, ($arn + "/*")],
            Condition: {Bool: {"aws:SecureTransport": "false"}}
        }]
    }')"
aws s3api put-bucket-tagging --bucket "$bucket" --region "$region" \
    --expected-bucket-owner "$account" \
    --tagging '{"TagSet":[{"Key":"Project","Value":"Blabbo"},{"Key":"Purpose","Value":"KnowledgeDocuments"}]}'
printf '%s\n' "$bucket"
