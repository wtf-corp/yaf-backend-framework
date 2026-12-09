namespace YAF.Http.Authentication;

/// <summary>
/// What <see cref="JwtBearerSetup.Register"/> read from the builder's configuration to choose the authentication schemes, while
/// <c>Program.cs</c> ran: whether it registered the scheme <see cref="ProviderSelection.TopLevelScheme"/> because <c>Auth:Jwt:Authority</c>
/// or <c>Auth:Jwt:Audiences</c> was set (<see cref="TopLevel"/>; <see langword="null"/> when <c>Bearer</c> is the one scheme, which reads
/// them when a request comes), whether <c>Auth:ApiKey:Enabled</c> was <see langword="true"/> (<see cref="ApiKeys"/>), the names of the
/// providers under <c>Auth:Jwt:Providers</c> (<see cref="Providers"/>), and whether a key of <see cref="Authentication.DevelopmentIssuer"/>
/// was configured under <c>Authentication:Schemes:Bearer:SigningKeys</c> (<see cref="DevelopmentIssuer"/>), trusted or not.
/// <see cref="RequiredExtensionPoints"/> compares it with the settings when <see cref="YafHttpExtensions.UseYafHttp"/> runs, so that a
/// value supplied after <see cref="YafHttpBuilder.AddAuthentication"/> fails the start instead of leaving the schemes out of step with the
/// options.
/// </summary>
internal sealed record AuthenticationRegistration(bool? TopLevel, bool ApiKeys, IReadOnlyList<string> Providers, bool DevelopmentIssuer);
