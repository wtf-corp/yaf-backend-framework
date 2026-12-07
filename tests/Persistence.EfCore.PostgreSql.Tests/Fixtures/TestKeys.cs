using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using YAF.Application.Security.Protection;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// The key rings of a host of the test model: a key generated in the test for each purpose of 09 §6, as Encryption:Keys:<purpose>:test and
// Encryption:Current:<purpose>, so every ring the host requires is there (15 §3.2).
internal static class TestKeys
{
    public static void AddTo(IHostApplicationBuilder builder)
        => builder.Configuration.AddInMemoryCollection(KeyPurposes.All.SelectMany(purpose => new[]
        {
            KeyValuePair.Create<string, string?>($"Encryption:Keys:{purpose}:test", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            KeyValuePair.Create<string, string?>($"Encryption:Current:{purpose}", "test"),
        }));
}
