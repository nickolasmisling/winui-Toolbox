using System.Collections.Generic;

namespace Toolbox.Extension.RealtimeApi.Core;

public sealed record GraphQlRequest(
    string EndpointUrl,
    string Query,
    string? VariablesJson = null,
    string? OperationName = null,
    IReadOnlyDictionary<string, string>? Headers = null);

public sealed record GraphQlResponse(
    bool IsSuccess,
    int StatusCode,
    long ElapsedMs,
    string RawBody,
    string FormattedBody,
    bool HasGraphQlErrors,
    string? ErrorMessage);

public sealed record GraphQlArgSummary(
    string Name,
    string TypeDisplay,
    string? DefaultValue,
    string? Description);

public sealed record GraphQlFieldSummary(
    string Name,
    string ReturnTypeDisplay,
    string? Description,
    IReadOnlyList<GraphQlArgSummary> Args);

public sealed record GraphQlTypeSummary(
    string Name,
    string Kind,
    string? Description,
    IReadOnlyList<GraphQlFieldSummary> Fields);

public sealed record GraphQlSchemaSummary(
    string? QueryTypeName,
    string? MutationTypeName,
    string? SubscriptionTypeName,
    IReadOnlyList<GraphQlFieldSummary> Queries,
    IReadOnlyList<GraphQlFieldSummary> Mutations,
    IReadOnlyList<GraphQlFieldSummary> Subscriptions,
    IReadOnlyList<GraphQlTypeSummary> Types);
