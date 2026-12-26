using Api.Bahn;
using Bfs.Seed.Auth;
using Bfs.Seed.Functions.Core;
using Bfs.Seed.Mcp;
using Bfs.Seed.OpenApi;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// Titel und Beschreibung von openapi.json (Swagger 2.0), das beim Build unter bin/.../openapi/ entsteht;
// daraus legt die Pipeline den Custom Connector an (Feature customConnector).
[assembly: OpenApiInfo("MCP Deutsche Bahn", Description = "Status und angemeldete Person. Die Fahrplanauskunft läuft über den MCP-Endpunkt.")]

var builder = FunctionsApplication.CreateBuilder(args);

builder.ConfigureFunctionsWebApplication();
builder.AddSeedCore();

// Zeit über TimeProvider statt DateTime.Now (api/BannedSymbols.txt): per Konstruktor holen, in Tests
// einen eigenen TimeProvider übergeben.
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddBahn();

// Feature sso aus project.yaml: Terraform setzt Seed__Features__Sso und die Auth-Settings.
// Dann verlangt jede HTTP-Function ein Token; Ausnahmen markiert [AllowAnonymous]. Ohne sso
// startet die API nicht, solange eine Function mit [RequireCapability], [RequireAnyRole],
// [AllowWithoutRole] oder [RequireScope] aufrufbar ist; die Beispiele schaltet infra/main.tf dann
// ab (sso_example_functions, lokal: local.settings.json). SsoTests prüft das im Build.
if (builder.Configuration.GetValue<bool>("Seed:Features:Sso"))
{
    builder.UseSeedAuth();
}

// Feature mcp aus project.yaml (setzt sso voraus): MCP-Endpunkt /api/mcp für Claude und
// andere KI-Werkzeuge. Werkzeuge sind Klassen mit [McpServerToolType], hier in Mcp/.
if (builder.Configuration.GetValue<bool>("Seed:Features:Mcp"))
{
    builder.AddSeedMcp()
        .WithToolsFromAssembly(typeof(Program).Assembly)
        .WithInstructions(
            "Zugfahrplan für die Reiseplanung. Übergib verbindungen_suchen Bahnhofsnamen direkt, die Kennung brauchst du selten. " +
            "Abfragen sind knapp begrenzt: Frage nur ab, was die Person braucht, nutze ein großes Zeitfenster und wiederhole nach einem Fehler nicht sofort. " +
            "Nenne beim Antworten Zeit und Gleis und sage dazu, wenn es reine Planzeiten sind.");
}

builder.Build().Run();
