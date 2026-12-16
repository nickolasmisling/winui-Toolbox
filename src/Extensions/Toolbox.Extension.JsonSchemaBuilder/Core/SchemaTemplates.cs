using System.Collections.Generic;
using System.Linq;

namespace Toolbox.Extension.JsonSchemaBuilder.Core;

/// <summary>
/// Built-in sample JSON / starter template descriptor for the JSON Schema Builder workspace.
/// </summary>
public sealed record SchemaTemplate(
    string Id,
    string Name,
    string Description,
    string Category,
    string SampleJson,
    SchemaDraft DefaultDraft = SchemaDraft.Draft202012);

/// <summary>
/// Built-in JSON templates covering common API, configuration, and domain modeling scenarios.
/// </summary>
public static class SchemaTemplates
{
    public static IReadOnlyList<SchemaTemplate> All { get; } = new[]
    {
        new SchemaTemplate(
            Id: "user-profile",
            Name: "User Profile",
            Description: "Account identity with UUID, email, URL, timestamps, nested address, and nullable bio.",
            Category: "Identity",
            SampleJson: """
            {
              "id": "550e8400-e29b-41d4-a716-446655440000",
              "username": "ada_lovelace",
              "email": "ada@example.com",
              "website": "https://analytical-engine.example.org",
              "age": 36,
              "isActive": true,
              "birthDate": "1815-12-10",
              "createdAt": "2026-01-15T09:30:00Z",
              "bio": null,
              "roles": [
                "admin",
                "maintainer"
              ],
              "address": {
                "street": "12 St James's Square",
                "city": "London",
                "postalCode": "SW1Y 4LB",
                "country": "GB"
              }
            }
            """),

        new SchemaTemplate(
            Id: "rest-api-response",
            Name: "REST API Response",
            Description: "Paginated API envelope with heterogeneous data items demonstrating schema merging.",
            Category: "API",
            SampleJson: """
            {
              "requestId": "9b1deb4d-3b7d-4bad-9bdd-2b0d7b3dcb6d",
              "status": "ok",
              "timestamp": "2026-06-01T14:22:10Z",
              "pagination": {
                "page": 1,
                "pageSize": 25,
                "totalItems": 142,
                "hasNext": true
              },
              "data": [
                {
                  "id": 1001,
                  "title": "Enable dark mode",
                  "score": 98,
                  "assigneeEmail": "dev1@example.com"
                },
                {
                  "id": 1002,
                  "title": "Optimize JSON parser",
                  "score": 94.5,
                  "dueDate": "2026-07-01"
                }
              ],
              "meta": {
                "version": "2.1.0",
                "region": "us-west-2"
              }
            }
            """),

        new SchemaTemplate(
            Id: "app-config",
            Name: "App Config",
            Description: "Service configuration with host IPv4, port, base URL, logging, and feature flags.",
            Category: "Configuration",
            SampleJson: """
            {
              "appName": "WinUI Toolbox Service",
              "environment": "production",
              "server": {
                "host": "127.0.0.1",
                "port": 8443,
                "tlsEnabled": true,
                "baseUrl": "https://api.toolbox.local:8443"
              },
              "logging": {
                "level": "Information",
                "retentionDays": 30,
                "structuredJson": true
              },
              "features": {
                "enableTelemetry": false,
                "maxUploadMb": 25.5
              },
              "allowedOrigins": [
                "https://app.toolbox.local",
                "https://admin.toolbox.local"
              ]
            }
            """),

        new SchemaTemplate(
            Id: "product-catalog",
            Name: "Product Catalog",
            Description: "E-commerce product catalog with SKU, pricing, inventory, dimensions, and optional discounts.",
            Category: "Commerce",
            SampleJson: """
            {
              "catalogId": "3f2504e0-4f89-41d3-9a0c-0305e82c3301",
              "updatedAt": "2026-08-20T18:05:45Z",
              "currency": "USD",
              "products": [
                {
                  "sku": "TBX-KEY-001",
                  "name": "Mechanical Keyboard",
                  "price": 149.99,
                  "stock": 42,
                  "inStock": true,
                  "tags": ["hardware", "peripherals"],
                  "dimensions": {
                    "widthCm": 36.2,
                    "heightCm": 3.8,
                    "weightKg": 0.95
                  },
                  "discountPercent": 10
                },
                {
                  "sku": "TBX-HUB-002",
                  "name": "USB-C Dock",
                  "price": 89,
                  "stock": 0,
                  "inStock": false,
                  "tags": ["accessories"],
                  "dimensions": {
                    "widthCm": 12.0,
                    "heightCm": 1.6,
                    "weightKg": 0.22
                  }
                }
              ]
            }
            """),

        new SchemaTemplate(
            Id: "blank-object",
            Name: "Blank Object",
            Description: "Empty root JSON object ready to design from scratch in the Visual Builder.",
            Category: "Starter",
            SampleJson: """
            {
            }
            """)
    };

    public static SchemaTemplate? FindById(string? id) =>
        All.FirstOrDefault(t => string.Equals(t.Id, id, System.StringComparison.OrdinalIgnoreCase));
}
