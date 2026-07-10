#!/bin/bash
# Runs inside LocalStack on startup — creates all required AWS resources.
# In production these are created via Terraform/CDK. Locally this script handles it.

echo "==> Initializing LocalStack resources..."

# S3 bucket
awslocal s3 mb s3://spendanalyzer-statements
awslocal s3api put-bucket-encryption \
  --bucket spendanalyzer-statements \
  --server-side-encryption-configuration '{
    "Rules": [{"ApplyServerSideEncryptionByDefault": {"SSEAlgorithm": "AES256"}}]
  }'

# SQS queue + Dead Letter Queue
awslocal sqs create-queue --queue-name spendanalyzer-jobs-dlq
DLQ_ARN=$(awslocal sqs get-queue-attributes \
  --queue-url http://localhost:4566/000000000000/spendanalyzer-jobs-dlq \
  --attribute-names QueueArn \
  --query Attributes.QueueArn --output text)

awslocal sqs create-queue \
  --queue-name spendanalyzer-jobs \
  --attributes "{
    \"VisibilityTimeout\": \"300\",
    \"RedrivePolicy\": \"{\\\"deadLetterTargetArn\\\":\\\"$DLQ_ARN\\\",\\\"maxReceiveCount\\\":\\\"3\\\"}\"
  }"

# DynamoDB table — single-table design
# PK (partition key) + SK (sort key) covers all entity types:
#   USER#{userId}  +  JOB#{jobId}        → ProcessingTransaction
#   USER#{userId}  +  PROFILE            → FinancialProfile
#   USER#{userId}  +  SESSION#{sessionId}→ ChatSession
awslocal dynamodb create-table \
  --table-name SpendAnalyzer \
  --attribute-definitions \
    AttributeName=PK,AttributeType=S \
    AttributeName=SK,AttributeType=S \
    AttributeName=Status,AttributeType=S \
  --key-schema \
    AttributeName=PK,KeyType=HASH \
    AttributeName=SK,KeyType=RANGE \
  --global-secondary-indexes '[{
    "IndexName": "StatusIndex",
    "KeySchema": [
      {"AttributeName": "Status", "KeyType": "HASH"},
      {"AttributeName": "SK",     "KeyType": "RANGE"}
    ],
    "Projection": {"ProjectionType": "ALL"}
  }]' \
  --billing-mode PAY_PER_REQUEST \
  --table-class STANDARD

echo "==> LocalStack initialization complete."
