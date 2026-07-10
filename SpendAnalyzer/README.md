# SpendAnalyzer — AI-Powered Financial Advisor

An AI financial advisor microservice built on .NET 8, Claude API, and AWS.
Users upload credit card PDF statements, receive an AI-powered spend analysis
by email, and can chat with a financial advisor that knows their full financial profile.

---

## Solution structure

```
SpendAnalyzer/
├── SpendAnalyzer.Core/          ← Class library: models, services, Claude, AWS
│   ├── Models/
│   │   ├── FinancialProfile.cs  ← Full financial profile data model
│   │   └── ProcessingTransaction.cs ← Job records, SQS messages, chat models
│   ├── Services/
│   │   ├── ClaudeService.cs     ← Anthropic API calls (PDF analysis + chat)
│   │   ├── AwsServices.cs       ← S3, SQS, DynamoDB, SES implementations
│   │   └── FinancialMetricsCalculator.cs ← Five-pillar scoring engine
│   ├── Prompts/
│   │   └── AdvisorPrompts.cs    ← All Claude prompts (system, PDF, chat)
│   ├── Config/
│   │   └── AppOptions.cs        ← Typed configuration classes
│   └── ServiceCollectionExtensions.cs ← DI registration for both projects
│
├── SpendAnalyzer.Api/           ← ASP.NET Core Web API (entry point #1)
│   ├── Program.cs               ← ← API starts here
│   ├── Controllers/
│   │   ├── UploadController.cs  ← POST /api/upload — accept PDF, return 202
│   │   ├── ProfileController.cs ← GET/PUT/PATCH /api/profile/{userId}
│   │   └── ChatAndJobsController.cs ← /api/chat + /api/jobs
│   ├── Middleware/
│   │   └── ErrorHandlingMiddleware.cs
│   ├── appsettings.json
│   └── appsettings.Development.json ← points to LocalStack
│
├── SpendAnalyzer.Worker/        ← .NET Worker Service (entry point #2)
│   ├── Program.cs               ← ← Worker starts here
│   ├── ProcessingWorker.cs      ← SQS polling loop + full processing pipeline
│   └── appsettings.json
│
├── spend-analyzer-ui/           ← Angular app (built in next step)
├── k8s/                         ← Kubernetes manifests (built in next step)
├── scripts/
│   └── localstack-init.sh       ← Creates AWS resources locally on startup
├── Dockerfile.api
├── Dockerfile.worker
├── docker-compose.yml           ← Full local stack
└── SpendAnalyzer.sln
```

---

## Prerequisites

| Tool | Version | Purpose |
|---|---|---|
| .NET SDK | 8.0+ | Build and run both services |
| Docker Desktop | Latest | Run everything via docker-compose |
| Node.js | 20+ | Angular UI (next step) |
| AWS CLI | Any | Optional — LocalStack handles local dev |

---

## Option A — Run locally with docker-compose (recommended first step)

This uses **LocalStack** to emulate S3, SQS, DynamoDB and SES locally.
You only need a real Anthropic API key — all AWS services are faked locally.

**1. Set your Anthropic API key**

```bash
# macOS / Linux
export ANTHROPIC_API_KEY=sk-ant-...

# Windows PowerShell
$env:ANTHROPIC_API_KEY = "sk-ant-..."
```

**2. Start everything**

```bash
cd SpendAnalyzer
docker-compose up --build
```

This starts:
- LocalStack on port 4566 (S3, SQS, DynamoDB, SES emulation)
- API on http://localhost:5000
- Worker (background, no port — polls SQS)
- Angular UI on http://localhost:4200 (when built)

**3. Swagger UI**

Open http://localhost:5000/swagger to explore all API endpoints interactively.

---

## Option B — Run services directly with dotnet run

Useful for debugging individual services in your IDE.

**1. Start LocalStack separately**

```bash
docker run -p 4566:4566 -e SERVICES=s3,sqs,dynamodb,ses localstack/localstack:3
```

**2. Run the init script to create AWS resources**

```bash
# Install awslocal if needed: pip install awscli-local
chmod +x scripts/localstack-init.sh
./scripts/localstack-init.sh
```

**3. Set environment variables**

```bash
export ANTHROPIC_API_KEY=sk-ant-...
export ASPNETCORE_ENVIRONMENT=Development    # makes API use appsettings.Development.json
export DOTNET_ENVIRONMENT=Development        # same for Worker
```

**4. Run the API**

```bash
cd SpendAnalyzer.Api
dotnet run
# API available at http://localhost:5000
# Swagger at http://localhost:5000/swagger
```

**5. Run the Worker (separate terminal)**

```bash
cd SpendAnalyzer.Worker
dotnet run
# Worker starts polling SQS immediately
# Watch the logs — it will say "polling for jobs..."
```

---

## API reference

### Upload a statement

```bash
curl -X POST http://localhost:5000/api/upload \
  -F "File=@/path/to/statement.pdf" \
  -F "UserId=user123" \
  -F "UserEmail=you@example.com" \
  -F "MonthlyIncome=5000" \
  -F "StatementMonth=2024-11"
```

**Response (202 Accepted)**
```json
{
  "jobId": "abc123...",
  "message": "Your statement is being analyzed. You will receive an email when complete.",
  "statusCheckUrl": "http://localhost:5000/api/jobs/abc123.../status"
}
```

---

### Check job status

```bash
curl "http://localhost:5000/api/jobs/abc123.../status?userId=user123"
```

**Response**
```json
{
  "jobId": "abc123...",
  "status": "Complete",
  "fileName": "statement.pdf",
  "overallHealthScore": 62,
  "summary": "...(Claude's full analysis)...",
  "completedAt": "2024-11-15T10:32:00Z"
}
```

---

### Create or update financial profile

```bash
curl -X PUT http://localhost:5000/api/profile/user123 \
  -H "Content-Type: application/json" \
  -d '{
    "age": 32,
    "currency": "USD",
    "income": {
      "active": { "salary": 5000 },
      "passive": { "dividendIncome": 200, "interestReceived": 50 }
    },
    "assets": {
      "liquid": { "cashAndSavings": 15000 },
      "investments": { "stocks": 30000, "mutualFunds": 20000 }
    },
    "liabilities": {
      "liabilities": [
        {
          "name": "Car loan",
          "outstandingBalance": 8000,
          "monthlyPayment": 350,
          "interestRatePercent": 6.5,
          "type": 2
        }
      ]
    }
  }'
```

**Response** — returns full profile with computed metrics and strength tier.

---

### Patch a single section (e.g. investments only)

```bash
curl -X PATCH http://localhost:5000/api/profile/user123/assets \
  -H "Content-Type: application/json" \
  -d '{
    "liquid": { "cashAndSavings": 18000 },
    "investments": { "stocks": 35000, "crypto": 2000 }
  }'
```

---

### Start a chat session

```bash
curl -X POST http://localhost:5000/api/chat/user123/sessions
```

**Response**
```json
{ "sessionId": "sess456...", "userId": "user123", "messages": [] }
```

---

### Chat with the advisor

```bash
curl -X POST http://localhost:5000/api/chat/user123/sessions/sess456.../messages \
  -H "Content-Type: application/json" \
  -d '{ "message": "Should I buy a new laptop for $1200 this month?" }'
```

**Response**
```json
{
  "sessionId": "sess456...",
  "userMessage": "Should I buy a new laptop for $1200 this month?",
  "advisorResponse": "Based on your profile... (Claude's personalized advice)",
  "turnNumber": 1
}
```

---

### Get processing history for a user

```bash
curl http://localhost:5000/api/jobs/user/user123
```

---

## How the async pipeline works

```
User uploads PDF
      │
      ▼
API validates → stores PDF in S3 → writes DynamoDB record (status: Queued)
      │
      ▼
API enqueues SQS message → returns 202 immediately
      │
      ▼ (worker picks up within seconds)
Worker dequeues → marks as Processing in DynamoDB
      │
      ▼
Downloads PDF from S3
      │
      ▼
Calls Claude API (PDF as native document block — no text extraction needed)
      │
      ▼
If profile exists: recomputes financial strength score
      │
      ▼
Updates DynamoDB (status: Complete, summary saved)
      │
      ▼
Sends HTML + text email via SES
      │
      ▼
Deletes SQS message (confirms success — prevents re-delivery)
```

**On failure:** SQS message is NOT deleted. It reappears after 5 minutes
and is retried up to 3 times. After 3 failures it goes to the Dead Letter Queue.

---

## Liability type enum reference

When creating liabilities via the API, use the numeric `type` value:

| Value | Type | Notes |
|---|---|---|
| 0 | Mortgage | Productive debt |
| 1 | StudentLoan | Productive debt |
| 2 | CarLoan | Depreciating asset |
| 3 | PersonalLoan | Neutral to negative |
| 4 | CreditCardBalance | Toxic — penalized heavily in scoring |
| 5 | BusinessLoan | Scored by ROI context |
| 6 | Other | |

---

## Environment variables reference

| Variable | Where | Description |
|---|---|---|
| `ANTHROPIC_API_KEY` | Both | Required. Your Anthropic API key. |
| `ASPNETCORE_ENVIRONMENT` | API | `Development` uses LocalStack config |
| `DOTNET_ENVIRONMENT` | Worker | `Development` uses LocalStack config |
| `AWS__ServiceURL` | Both | Override for LocalStack: `http://localhost:4566` |

All other config lives in `appsettings.json` / `appsettings.Development.json`.

---

## What's next

- **Step 4**: Angular UI — file upload component, profile builder, chat interface
- **Step 5**: Kubernetes manifests for EKS deployment
- **Step 6**: Terraform for production AWS infrastructure (S3, SQS, DynamoDB, IAM roles)
