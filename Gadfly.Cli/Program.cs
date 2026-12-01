using Gadfly.Cli;
using Microsoft.Extensions.Configuration;
using MindAttic.Vault.Configuration;

// Legion takes Gadfly's keys from MindAttic Vault: its assignment on Vault's Keys tab, else the shared order.
MindAttic.Legion.MindAtticCredentialStore.AppId = "Gadfly";
// Same wiring as Gadfly.Server's GadflyServices.cs, so the terminal "gadfly exam"/"interrogate"/"examine"
// commands see the same dev-box keys the web app does (GAD-T1010).
var config = new ConfigurationBuilder().AddMindAtticVaultFiles(o => o.Buckets = new[] { "LLM" }).Build();
MindAttic.Legion.MindAtticCredentialStore.UseConfiguration(config);

return await GadflyCli.RunAsync(args);
