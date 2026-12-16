using System;
using System.Collections.Generic;
using System.Linq;

namespace Toolbox.Extension.DiagramStudio.Core;

/// <summary>
/// Built-in starter diagrams (Flowchart LR/TD, Sequence, ER) and quick-insert DSL snippets.
/// </summary>
public static class DiagramTemplates
{
    public static IReadOnlyList<DiagramTemplate> All { get; } =
    [
        new DiagramTemplate
        {
            Id = "winui-toolbox-arch",
            Name = "WinUI Toolbox Architecture",
            Description = "Dynamic plugin workbench architecture with AssemblyLoadContext host, shared contracts, and pure-C# extensions.",
            Kind = DiagramKind.Flowchart,
            Code = """
                %% WinUI 3 Toolbox Dynamic Plugin Architecture
                flowchart LR
                    User([Developer]) ==> Shell[Toolbox Host Shell]

                    subgraph CoreHost [Workbench Host]
                        Shell --> Loader{{Plugin ALC Loader}}
                        Shell --> Registry{Command & Action Bus}
                        Loader --> Manifest[extension.json Discovery]
                    end

                    subgraph Extensions [Dynamic Extensions]
                        Registry -->|File Actions| Explorer(File Explorer)
                        Registry -->|Queries| DataStudio(Data Studio)
                        Registry -->|Diagrams| DiagramStudio(Diagram Studio)
                    end

                    DataStudio -.-> Settings[(Local Settings Store)]
                    DiagramStudio -.-> Settings
                """
        },
        new DiagramTemplate
        {
            Id = "oauth2-auth-flow",
            Name = "OAuth2 Auth Flow",
            Description = "PKCE Authorization Code sequence across Browser, API Gateway, Auth Server, and Resource API.",
            Kind = DiagramKind.Sequence,
            Code = """
                %% OAuth2 Authorization Code + PKCE Sequence
                sequenceDiagram
                    actor User as Browser App
                    participant GW as API Gateway
                    participant Auth as Auth Server
                    participant API as Resource API

                    User->>Auth: GET /authorize (PKCE challenge)
                    Auth-->>User: 302 Redirect ?code=xyz
                    User->>GW: POST /token (code + verifier)
                    GW->>Auth: Validate code & PKCE
                    Auth->>Auth: Sign RS256 Access JWT
                    Auth-->>GW: 200 OK (access_token)
                    Note over User,GW: Bearer token cached in memory
                    User->>GW: GET /v1/projects (Bearer JWT)
                    GW->>API: Forward verified claims
                    API-->>User: 200 OK (JSON payload)
                """
        },
        new DiagramTemplate
        {
            Id = "ecommerce-er-model",
            Name = "E-Commerce Data Model",
            Description = "Normalized relational schema covering customers, orders, line items, products, and payments.",
            Kind = DiagramKind.EntityRelationship,
            Code = """
                %% E-Commerce Core Relational Schema
                erDiagram
                    CUSTOMER ||--o{ ORDER : places
                    ORDER ||--|{ ORDER_ITEM : contains
                    PRODUCT ||--o{ ORDER_ITEM : referenced_by
                    ORDER ||--|| PAYMENT : settled_by

                    CUSTOMER {
                        uuid id PK
                        string email UK
                        string full_name
                        datetime created_at
                    }

                    ORDER {
                        uuid id PK
                        uuid customer_id FK
                        string status
                        decimal total_amount
                    }

                    ORDER_ITEM {
                        uuid id PK
                        uuid order_id FK
                        uuid product_id FK
                        int quantity
                    }

                    PRODUCT {
                        uuid id PK
                        string sku UK
                        string title
                        decimal unit_price
                    }

                    PAYMENT {
                        uuid id PK
                        uuid order_id FK
                        string provider
                        string state
                    }
                """
        },
        new DiagramTemplate
        {
            Id = "cicd-release-pipeline",
            Name = "CI/CD Release Pipeline",
            Description = "Automated build, test, security scan, staging gate with rollback loop, and production rollout.",
            Kind = DiagramKind.Flowchart,
            Code = """
                %% Continuous Delivery Pipeline
                flowchart TD
                    Commit([Git Push / PR]) --> Build[Build & Compile x64]
                    Build --> UnitTests(Run Unit Tests)
                    Build --> Scan{{Security & Lint Scan}}
                    UnitTests --> Gate{Quality Gate Pass?}
                    Scan --> Gate
                    Gate -->|No · Fix| Build
                    Gate -->|Yes| Stage[Deploy to Staging]
                    Stage --> Smoke{Smoke Checks OK?}
                    Smoke -.->|Rollback| Stage
                    Smoke ==>|Approve| Canary(Canary 10% Traffic)
                    Canary ==> Prod[(Production Cluster)]
                """
        },
        new DiagramTemplate
        {
            Id = "incident-triage-flow",
            Name = "Incident Triage Flow",
            Description = "On-call alert routing, severity decision tree, mitigation loop, and post-incident review.",
            Kind = DiagramKind.Flowchart,
            Code = """
                %% Production Incident Triage Workflow
                flowchart TD
                    Alert([Pager Alert Fired]) --> Triage[Inspect Telemetry & Logs]
                    Triage --> Sev{Severity P1 / P2?}
                    Sev ==>|P1 Critical| WarRoom{{Open Incident Bridge}}
                    Sev -->|P2 Degraded| Queue(Assign Service Owner)
                    WarRoom --> Mitigate[Apply Hotfix / Failover]
                    Queue --> Mitigate
                    Mitigate --> Health{Metrics Recovered?}
                    Health -.->|Still Firing| Mitigate
                    Health -->|Healthy| Comms(Send Status Update)
                    Comms --> Postmortem[(Write Postmortem Doc)]
                """
        }
    ];

    public static IReadOnlyList<DiagramSnippet> QuickSnippets { get; } =
    [
        new DiagramSnippet
        {
            Id = "node",
            Label = "Node",
            Badge = "BOX",
            Description = "Insert a rectangle service node",
            Code = "    Svc[New Service]"
        },
        new DiagramSnippet
        {
            Id = "decision",
            Label = "Decision",
            Badge = "IF",
            Description = "Insert a diamond decision branch",
            Code = "    Check{Condition Met?}\n    Check -->|Yes| Pass(Continue)\n    Check -->|No| Fail[Handle Error]"
        },
        new DiagramSnippet
        {
            Id = "database",
            Label = "Database",
            Badge = "DB",
            Description = "Insert a database cylinder node",
            Code = "    Store[(Primary Database)]"
        },
        new DiagramSnippet
        {
            Id = "subgraph",
            Label = "Subgraph",
            Badge = "GRP",
            Description = "Insert a grouped subgraph container",
            Code = "    subgraph Cluster [Service Cluster]\n        WorkerA[Worker A] --> WorkerB[Worker B]\n    end"
        },
        new DiagramSnippet
        {
            Id = "arrow",
            Label = "Arrow",
            Badge = "-->",
            Description = "Insert a labeled connector arrow",
            Code = "    Source -->|calls| Target"
        },
        new DiagramSnippet
        {
            Id = "sequence-msg",
            Label = "Sequence Message",
            Badge = "SEQ",
            Description = "Insert request & response sequence messages",
            Code = "    Client->>Service: Request payload\n    Service-->>Client: 200 OK"
        },
        new DiagramSnippet
        {
            Id = "er-entity",
            Label = "ER Entity",
            Badge = "ER",
            Description = "Insert an ER entity block with PK/FK columns",
            Code = "    AUDIT_LOG {\n        uuid id PK\n        uuid actor_id FK\n        string action\n        datetime created_at\n    }"
        }
    ];

    public static DiagramTemplate Default => All[0];

    public static DiagramTemplate FindById(string? idOrName)
    {
        if (string.IsNullOrWhiteSpace(idOrName))
        {
            return Default;
        }

        string trimmed = idOrName.Trim();
        return All.FirstOrDefault(t =>
            string.Equals(t.Id, trimmed, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Name, trimmed, StringComparison.OrdinalIgnoreCase)) ?? Default;
    }

    public static string CreateBlankDiagram(DiagramKind kind = DiagramKind.Flowchart) => kind switch
    {
        DiagramKind.Sequence => """
            sequenceDiagram
                participant Client as Client App
                participant API as Backend API
                Client->>API: GET /health
                API-->>Client: 200 OK
            """,
        DiagramKind.EntityRelationship => """
            erDiagram
                USER ||--o{ PROJECT : owns
                USER {
                    uuid id PK
                    string email UK
                }
                PROJECT {
                    uuid id PK
                    uuid owner_id FK
                    string name
                }
            """,
        _ => """
            flowchart LR
                Start([Start]) --> Process[Process Input]
                Process --> Decision{Valid?}
                Decision -->|Yes| Save[(Save Result)]
                Decision -->|No| Retry(Return Error)
            """
    };
}
