namespace YAF.Samples.Conference.Catalog.Application.Sessions.CountSessionsAcrossTenants;

/// <summary>The outcome of <see cref="CountSessionsAcrossTenantsQuery"/>.</summary>
/// <param name="Count">How many sessions all tenants have together.</param>
public sealed record CountSessionsAcrossTenantsResponse(int Count);
