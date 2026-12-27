using MSUO.Logic;
using System.Security.Cryptography;
using System.Collections.Concurrent;

namespace HelloWorld;

/// <summary>Repeatable, demo-only signup. No application database is needed.</summary>
public sealed class SignUp : LogicNode
{
    private const string DemoEmail = "hello@world";
    private const string DemoPassword = "HelloWorld!";
    // One demonstration account, replaced on each successful signup.
    // The sample has no protected server-side actions or session validation.
    private static readonly ConcurrentDictionary<string, string> DemoAccounts = new(StringComparer.Ordinal);

    public SignUp() : base("SignUp") { }

    public override Task<Data> Execute(Data data)
    {
        base._sign(data);

        Data form = data.id == "SignUp" ? data : data.GetLeaf("SignUp");
        string email = form?.value?["E-Mail"]?.ToString() ?? "";
        string password = form?.value?["Password"]?.ToString() ?? "";

        if (!string.Equals(email, DemoEmail, StringComparison.Ordinal) ||
            !string.Equals(password, DemoPassword, StringComparison.Ordinal))
        {
            return Task.FromResult(Data.Ack("Failure", "Use the demo email and password."));
        }

        // Real random response token, not a hardcoded frontend token.
        string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        DemoAccounts[email] = token;

        Data response = Data.Ack("Success", "HelloWorld signup successful.");
        response.value["AuthToken"] = token;
        response.value["E-Mail"] = email;
        return Task.FromResult(response);
    }
}
