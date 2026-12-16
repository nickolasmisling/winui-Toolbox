using System.Collections.Generic;

namespace Toolbox.Extension.DataStudio.Core;

public sealed record DataStudioPreset(
    string Id,
    string Name,
    string Description,
    DataFormat SourceFormat,
    DataFormat DefaultTargetFormat,
    string DefaultTableName,
    string SampleContent,
    IReadOnlyList<string> ExampleQueries);

public sealed record QuickConversionPreset(
    string Id,
    string Label,
    DataFormat SourceFormat,
    DataFormat TargetFormat,
    string SamplePresetId);

/// <summary>
/// Five realistic starter datasets (YAML, JSON, TOML, XML, CSV) and quick format conversion presets.
/// </summary>
public static class DataStudioPresets
{
    public static IReadOnlyList<DataStudioPreset> All { get; } =
    [
        new DataStudioPreset(
            Id: "k8s-deployment",
            Name: "Kubernetes YAML Config",
            Description: "Production microservice deployment with replicas, containers, env vars & probes.",
            SourceFormat: DataFormat.Yaml,
            DefaultTargetFormat: DataFormat.Json,
            DefaultTableName: "k8s_containers",
            SampleContent:
                """
                # Kubernetes Deployment manifest
                apiVersion: apps/v1
                kind: Deployment
                metadata:
                  name: checkout-api
                  namespace: production
                  labels:
                    app: checkout-api
                    tier: backend
                    version: "2.4.1"
                spec:
                  replicas: 3
                  strategy:
                    type: RollingUpdate
                    maxSurge: 1
                  template:
                    spec:
                      containers:
                        - name: checkout-api
                          image: ghcr.io/acme/checkout-api:2.4.1
                          port: 8080
                          cpuLimit: 500
                          memoryMb: 512
                          ready: true
                          env:
                            - name: ASPNETCORE_ENVIRONMENT
                              value: Production
                            - name: CACHE_TTL_SECONDS
                              value: 300
                        - name: metrics-sidecar
                          image: prom/statsd-exporter:0.26.0
                          port: 9102
                          cpuLimit: 100
                          memoryMb: 128
                          ready: true
                          env:
                            - name: METRICS_PREFIX
                              value: checkout
                        - name: log-shipper
                          image: fluent/fluent-bit:3.0.4
                          port: 2020
                          cpuLimit: 150
                          memoryMb: 192
                          ready: false
                """,
            ExampleQueries:
            [
                "$.spec.template.spec.containers[*].name",
                "$.spec.template.spec.containers[?(@.ready == true)].image",
                "$.spec.template.spec.containers[?(@.memoryMb > 150)]",
                "$..env[*].name",
                "$.metadata.labels"
            ]),

        new DataStudioPreset(
            Id: "ecommerce-orders",
            Name: "E-Commerce Orders JSON",
            Description: "Array of customer orders with nested buyer details, status, amounts & line items.",
            SourceFormat: DataFormat.Json,
            DefaultTargetFormat: DataFormat.Yaml,
            DefaultTableName: "orders",
            SampleContent:
                """
                [
                  {
                    "id": "ORD-1001",
                    "status": "shipped",
                    "paid": true,
                    "total": 149.95,
                    "itemCount": 2,
                    "region": "us-west",
                    "customer": {
                      "name": "Maya Lin",
                      "tier": "gold"
                    },
                    "tags": ["express", "gift"]
                  },
                  {
                    "id": "ORD-1002",
                    "status": "processing",
                    "paid": true,
                    "total": 42.50,
                    "itemCount": 1,
                    "region": "eu-central",
                    "customer": {
                      "name": "Jonas Weber",
                      "tier": "standard"
                    },
                    "tags": ["standard"]
                  },
                  {
                    "id": "ORD-1003",
                    "status": "shipped",
                    "paid": true,
                    "total": 289.00,
                    "itemCount": 4,
                    "region": "us-east",
                    "customer": {
                      "name": "Priya Patel",
                      "tier": "platinum"
                    },
                    "tags": ["express", "priority"]
                  },
                  {
                    "id": "ORD-1004",
                    "status": "pending",
                    "paid": false,
                    "total": 18.75,
                    "itemCount": 1,
                    "region": "us-west",
                    "customer": {
                      "name": "Carlos Ruiz",
                      "tier": "standard"
                    },
                    "tags": []
                  },
                  {
                    "id": "ORD-1005",
                    "status": "delivered",
                    "paid": true,
                    "total": 112.40,
                    "itemCount": 3,
                    "region": "ap-south",
                    "customer": {
                      "name": "Aiko Sato",
                      "tier": "gold"
                    },
                    "tags": ["insured"]
                  }
                ]
                """,
            ExampleQueries:
            [
                "$[*].customer.name",
                "$[?(@.total > 100)]",
                "$[?(@.status == \"shipped\")].id",
                "$[?(@.paid == false)]",
                "$[-1]",
                "$[0:3].id"
            ]),

        new DataStudioPreset(
            Id: "app-config",
            Name: "App Config TOML",
            Description: "Service configuration with tables, nested settings, inline arrays & [[services]] array-of-tables.",
            SourceFormat: DataFormat.Toml,
            DefaultTargetFormat: DataFormat.Json,
            DefaultTableName: "services",
            SampleContent:
                """
                # WinUI Toolbox Gateway Configuration
                title = "WinUI Toolbox Gateway"
                environment = "production"
                debug = false

                [server]
                host = "0.0.0.0"
                port = 8443
                tls_enabled = true
                allowed_origins = ["https://toolbox.local", "https://api.toolbox.local"]

                [database]
                engine = "sqlite"
                pool_size = 16
                timeout_ms = 5000
                wal_mode = true

                [[services]]
                name = "auth-service"
                endpoint = "https://auth.internal:9001"
                timeout_ms = 1200
                retries = 3
                enabled = true

                [[services]]
                name = "billing-service"
                endpoint = "https://billing.internal:9002"
                timeout_ms = 3500
                retries = 2
                enabled = true

                [[services]]
                name = "legacy-sync"
                endpoint = "http://sync.internal:9009"
                timeout_ms = 8000
                retries = 1
                enabled = false
                """,
            ExampleQueries:
            [
                "$.services[*].name",
                "$.services[?(@.enabled == true)]",
                "$.services[?(@.timeout_ms > 2000)].name",
                "$..timeout_ms",
                "$.server.allowed_origins[*]"
            ]),

        new DataStudioPreset(
            Id: "product-catalog",
            Name: "Product Catalog XML",
            Description: "XML catalog with attributes (@sku, @currency), nested elements & repeated <product> nodes.",
            SourceFormat: DataFormat.Xml,
            DefaultTargetFormat: DataFormat.Json,
            DefaultTableName: "products",
            SampleContent:
                """
                <?xml version="1.0" encoding="utf-8"?>
                <catalog version="2.1" currency="USD">
                  <product sku="HW-101" category="Audio">
                    <name>Studio Monitor Headphones</name>
                    <price>129.99</price>
                    <stock>42</stock>
                    <inStock>true</inStock>
                    <rating>4.8</rating>
                  </product>
                  <product sku="HW-204" category="Input">
                    <name>Mechanical Low-Profile Keyboard</name>
                    <price>89.50</price>
                    <stock>18</stock>
                    <inStock>true</inStock>
                    <rating>4.7</rating>
                  </product>
                  <product sku="AC-309" category="Accessories">
                    <name>Braided USB-C Cable 2m</name>
                    <price>14.99</price>
                    <stock>215</stock>
                    <inStock>true</inStock>
                    <rating>4.5</rating>
                  </product>
                  <product sku="HW-412" category="Display">
                    <name>4K Portable OLED Monitor</name>
                    <price>349.00</price>
                    <stock>0</stock>
                    <inStock>false</inStock>
                    <rating>4.9</rating>
                  </product>
                </catalog>
                """,
            ExampleQueries:
            [
                "$.catalog.product[*].name",
                "$.catalog.product[?(@.price < 100)]",
                "$.catalog.product[?(@.inStock == true)].name",
                "$..@sku",
                "$.catalog.product[?(@.rating >= 4.8)]"
            ]),

        new DataStudioPreset(
            Id: "service-metrics",
            Name: "Service Metrics CSV",
            Description: "RFC-4180 telemetry CSV with latency percentiles, RPS, error rates & region labels.",
            SourceFormat: DataFormat.Csv,
            DefaultTargetFormat: DataFormat.Json,
            DefaultTableName: "service_metrics",
            SampleContent:
                """
                service,region,rps,p50Ms,p95Ms,errorRate,healthy
                api-gateway,us-east,1420,11.2,34.8,0.12,true
                checkout-api,us-east,580,28.4,92.5,0.45,true
                search-index,us-west,910,16.0,48.2,0.08,true
                payments-core,eu-central,310,41.5,148.0,1.85,false
                notifications,ap-south,740,9.8,29.4,0.05,true
                inventory-sync,us-west,215,52.1,210.6,2.40,false
                """,
            ExampleQueries:
            [
                "$[?(@.errorRate > 1.0)]",
                "$[?(@.healthy == false)].service",
                "$[?(@.region == \"us-east\")]",
                "$[*].p95Ms",
                "$[0:3].service"
            ])
    ];

    public static IReadOnlyList<QuickConversionPreset> QuickConversions { get; } =
    [
        new("json-to-yaml", "JSON → YAML", DataFormat.Json, DataFormat.Yaml, "ecommerce-orders"),
        new("yaml-to-json", "YAML → JSON", DataFormat.Yaml, DataFormat.Json, "k8s-deployment"),
        new("json-to-xml", "JSON → XML", DataFormat.Json, DataFormat.Xml, "ecommerce-orders"),
        new("csv-to-json", "CSV → JSON", DataFormat.Csv, DataFormat.Json, "service-metrics"),
        new("toml-to-json", "TOML → JSON", DataFormat.Toml, DataFormat.Json, "app-config")
    ];

    public static DataStudioPreset FindById(string id)
    {
        foreach (DataStudioPreset preset in All)
        {
            if (preset.Id == id) return preset;
        }
        return All[0];
    }
}
