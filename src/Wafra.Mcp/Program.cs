using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using Wafra.Core;
using Wafra.Mcp;

// stdout is the MCP channel: everything human-readable goes to stderr, and never amounts or notes.
// UTF-8 (no BOM) so the Arabic notice is readable in client logs; the SDK writes MCP frames to the raw stdout stream as UTF-8.
Console.OutputEncoding = new System.Text.UTF8Encoding(false);
var stderr = Console.Error;

WafraMcpOptions options;
try { options = Cli.Parse(args); }
catch (ArgumentException e)
{
    stderr.WriteLine("wafra-mcp: " + e.Message);
    stderr.WriteLine(Cli.Usage);
    return 2;
}

stderr.WriteLine($"""
    Wafra MCP server (stdio) | خادم وفرة MCP
      ledger: {Path.GetFullPath(options.LedgerPath)}
      mode:   {(options.AllowWrite ? "READ + WRITE (--allow-write): backups, audit log and undo are on" : "READ-ONLY (start with --allow-write to let the assistant add records)")}
    PRIVACY: whatever the AI client reads through this server (amounts, notes, names) may be sent to that client's AI provider.
    خصوصية: كل ما يقرؤه تطبيق الذكاء الاصطناعي عبر هذا الخادم (مبالغ، ملاحظات، أسماء) قد يُرسل إلى مزوّد الذكاء الاصطناعي.
    """);

var ledger = new LedgerStore(options);
try { ledger.EnsureExists(); }
catch (FileNotFoundException e) { stderr.WriteLine("wafra-mcp: " + e.Message); return 2; }
catch (DomainException e) { stderr.WriteLine("wafra-mcp: cannot open the ledger: " + Texts.Domain(e)); return 2; }
catch (Exception e) when (e is IOException or UnauthorizedAccessException) { stderr.WriteLine("wafra-mcp: cannot open the ledger: " + e.Message); return 2; }

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = false, Args = Array.Empty<string>() });
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
// Warning+ only: lower levels of the SDK can include request payloads (amounts/notes).
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.Services.AddSingleton(ledger);
var mcp = builder.Services
    .AddMcpServer(o =>
    {
        o.ServerInfo = new Implementation { Name = "wafra", Title = "Wafra | وفرة household money", Version = "1.0.0" };
        o.ServerInstructions =
            "Wafra (وفرة) is a household money manager (Arabic/English, Jordan-first). Start with get_overview. " +
            "Amounts are in the ledger currency (JOD = 3 decimals). Categories accept English or Arabic names. " +
            (options.AllowWrite
                ? "Writes are enabled: confirm ambiguous entries with the user, and use undo_last_write to revert a mistake."
                : "This server is read-only; the write tools are not available.");
    })
    .WithStdioServerTransport()
    .WithTools<ReadTools>(Output.Json)
    .WithResources<WafraResources>()
    .WithPrompts<WafraPrompts>();
if (options.AllowWrite) mcp.WithTools<WriteTools>(Output.Json);

await builder.Build().RunAsync();
return 0;

namespace Wafra.Mcp
{
    /// <summary>wafra-mcp --ledger &lt;file&gt; [--allow-write] [--lang ar|en]</summary>
    public static class Cli
    {
        public const string Usage = "usage: wafra-mcp --ledger <path to a Wafra JSON backup/ledger file> [--allow-write] [--lang ar|en]";

        public static WafraMcpOptions Parse(string[] args)
        {
            string? ledger = null, lang = null; var write = false;
            for (var i = 0; i < args.Length; i++)
            {
                var a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value.");
                switch (a)
                {
                    case "--ledger" or "-l": ledger = Next(); break;
                    case "--allow-write" or "-w": write = true; break;
                    case "--lang": lang = Next().ToLowerInvariant(); break;
                    case "--help" or "-h" or "-?": throw new ArgumentException("help");
                    default:
                        if (a.StartsWith("--ledger=", StringComparison.Ordinal)) ledger = a["--ledger=".Length..];
                        else if (a.StartsWith("--lang=", StringComparison.Ordinal)) lang = a["--lang=".Length..].ToLowerInvariant();
                        else throw new ArgumentException($"unknown argument \"{a}\".");
                        break;
                }
            }
            if (string.IsNullOrWhiteSpace(ledger)) throw new ArgumentException("--ledger is required.");
            if (lang is not (null or "ar" or "en")) throw new ArgumentException("--lang must be ar or en.");
            return new WafraMcpOptions { LedgerPath = ledger, AllowWrite = write, Lang = lang };
        }
    }
}
