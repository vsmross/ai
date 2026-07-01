-- Run this against a scratch/dev database before testing the MCP server.
-- This is intentionally a small, low-risk schema to test guardrails against.

CREATE TABLE dbo.Customers (
    CustomerId   INT IDENTITY PRIMARY KEY,
    Name         NVARCHAR(200) NOT NULL,
    Email        NVARCHAR(200) NOT NULL,
    CreatedAt    DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);

CREATE TABLE dbo.Products (
    ProductId    INT IDENTITY PRIMARY KEY,
    Name         NVARCHAR(200) NOT NULL,
    Price        DECIMAL(10,2) NOT NULL,
    StockQty     INT NOT NULL DEFAULT 0
);

CREATE TABLE dbo.Orders (
    OrderId      INT IDENTITY PRIMARY KEY,
    CustomerId   INT NOT NULL REFERENCES dbo.Customers(CustomerId),
    OrderDate    DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    Status       NVARCHAR(20) NOT NULL DEFAULT 'pending'
);

CREATE TABLE dbo.OrderItems (
    OrderItemId  INT IDENTITY PRIMARY KEY,
    OrderId      INT NOT NULL REFERENCES dbo.Orders(OrderId),
    ProductId    INT NOT NULL REFERENCES dbo.Products(ProductId),
    Quantity     INT NOT NULL,
    UnitPrice    DECIMAL(10,2) NOT NULL
);

-- The one table the agent is allowed to WRITE to in this demo - deliberately
-- low blast-radius (no FK relationships into financial/order data).
CREATE TABLE dbo.Tasks (
    TaskId       INT IDENTITY PRIMARY KEY,
    Title        NVARCHAR(200) NOT NULL,
    Status       NVARCHAR(20) NOT NULL DEFAULT 'pending',
    AssignedTo   NVARCHAR(100) NULL,
    CreatedAt    DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);

-- Seed data
INSERT INTO dbo.Customers (Name, Email) VALUES
    ('Maya Rodriguez', 'maya@example.com'),
    ('Tom Becker', 'tom@example.com'),
    ('Priya Shah', 'priya@example.com');

INSERT INTO dbo.Products (Name, Price, StockQty) VALUES
    ('Widget A', 9.99, 500),
    ('Widget B', 14.99, 200),
    ('Gadget X', 49.99, 50);

INSERT INTO dbo.Orders (CustomerId, Status) VALUES
    (1, 'completed'),
    (2, 'pending'),
    (1, 'completed');

INSERT INTO dbo.OrderItems (OrderId, ProductId, Quantity, UnitPrice) VALUES
    (1, 1, 3, 9.99),
    (1, 2, 1, 14.99),
    (2, 3, 1, 49.99),
    (3, 1, 10, 9.99);

INSERT INTO dbo.Tasks (Title, Status, AssignedTo) VALUES
    ('Review Q3 numbers', 'pending', 'maya'),
    ('Update product catalog', 'pending', NULL);

-- Useful index to demonstrate the cost estimator rejecting a missing-index scan:
-- without this, "SELECT * FROM Orders WHERE Status = 'pending'" on a large table
-- triggers a full scan and a high estimated cost.
-- CREATE INDEX IX_Orders_Status ON dbo.Orders(Status);
