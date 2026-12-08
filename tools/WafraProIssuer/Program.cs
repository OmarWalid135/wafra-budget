// Wafra Pro issuer (owner only). Usage:
//   dotnet run --project tools/WafraProIssuer -- keygen <private-key.pem path OUTSIDE the repo>
//       creates a P-256 key; prints the public key (SPKI base64) to paste into ProCode.ProductionPublicKeySpki
//   dotnet run --project tools/WafraProIssuer -- issue <private-key.pem> [count=1]
//       prints signed codes WAFRA1-<base64url(payload)>.<base64url(signature)> (format: Wafra.Core.ProCode)
//   dotnet run --project tools/WafraProIssuer -- pubkey <private-key.pem>
//   dotnet run --project tools/WafraProIssuer -- verify <code> [public-key-spki-base64]
using System.Security.Cryptography;
using Wafra.Core;

const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O/1/I

static int Usage()
{
    Console.Error.WriteLine("usage: keygen <key.pem> | issue <key.pem> [count] | pubkey <key.pem> | verify <code> [spki-base64]");
    return 1;
}

static bool InsideGitRepo(string path)
{
    for (var d = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path))!); d is not null; d = d.Parent)
        if (Directory.Exists(Path.Combine(d.FullName, ".git")) || File.Exists(Path.Combine(d.FullName, ".git"))) return true;
    return false;
}

static ECDsa LoadKey(string path)
{
    if (InsideGitRepo(path)) Console.Error.WriteLine("WARNING: the private key is inside a git working tree. Move it out of the repo.");
    var ec = ECDsa.Create();
    ec.ImportFromPem(File.ReadAllText(path));
    return ec;
}

if (args.Length < 1) return Usage();
switch (args[0])
{
    case "keygen" when args.Length == 2:
    {
        var path = args[1];
        if (InsideGitRepo(path)) { Console.Error.WriteLine("Refusing: choose a path outside any git repository."); return 2; }
        if (File.Exists(path)) { Console.Error.WriteLine("Refusing to overwrite " + path); return 2; }
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        File.WriteAllText(path, ec.ExportPkcs8PrivateKeyPem());
        Console.WriteLine(Convert.ToBase64String(ec.ExportSubjectPublicKeyInfo()));
        return 0;
    }
    case "pubkey" when args.Length == 2:
    {
        using var ec = LoadKey(args[1]);
        Console.WriteLine(Convert.ToBase64String(ec.ExportSubjectPublicKeyInfo()));
        return 0;
    }
    case "issue" when args.Length is 2 or 3:
    {
        var count = args.Length == 3 ? int.Parse(args[2]) : 1;
        if (count is < 1 or > 10000) return Usage();
        using var ec = LoadKey(args[1]);
        var verifier = new EcdsaEntitlementVerifier(Convert.ToBase64String(ec.ExportSubjectPublicKeyInfo()));
        for (var n = 0; n < count; n++)
        {
            var id = new string(Enumerable.Range(0, 8).Select(_ => Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]).ToArray());
            var payload = ProCode.BuildPayload(id, DateOnly.FromDateTime(DateTime.UtcNow));
            var sig = ec.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            var code = ProCode.Format(payload, sig);
            if (!await verifier.VerifyAsync(payload, sig)) throw new InvalidOperationException("self-check failed");
            Console.WriteLine(code);
        }
        return 0;
    }
    case "verify" when args.Length is 2 or 3:
    {
        if (!ProCode.TryParse(args[1], out var p)) { Console.WriteLine("malformed"); return 3; }
        var ok = await new EcdsaEntitlementVerifier(args.Length == 3 ? args[2] : null).VerifyAsync(p!.Payload, p.Signature);
        Console.WriteLine(ok ? $"valid: id {p.Id}, issued {p.Issued:yyyy-MM-dd}" : "INVALID signature");
        return ok ? 0 : 3;
    }
    default:
        return Usage();
}
