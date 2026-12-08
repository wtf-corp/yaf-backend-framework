namespace YAF.Http.Authentication;

/// <summary>
/// What <see cref="JwtBearerSetup.Register"/> read from the builder's configuration to choose the authentication schemes, while
/// <c>Program.cs</c> ran: whether <c>Auth:Jwt:Authority</c> or <c>Auth:Jwt:Audiences</c> was set (<see cref="TopLevel"/>), and whether
/// <c>Auth:ApiKey:Enabled</c> was <see langword="true"/> (<see cref="ApiKeys"/>). <see cref="RequiredExtensionPoints"/> compares it with
/// the settings when <see cref="YafHttpExtensions.UseYafHttp"/> runs, so that a value supplied after
/// <see cref="YafHttpBuilder.AddAuthentication"/> fails the start instead of leaving the schemes out of step with the options.
/// </summary>
internal sealed record AuthenticationRegistration(bool TopLevel, bool ApiKeys);
