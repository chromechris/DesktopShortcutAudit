using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace DesktopShortcutAudit;

internal static class StoreInventory
{
 // Keep the Windows package policy check, including NonRemovable. An AppsFolder
 // identity alone does not distinguish user apps from bundled system packages.
 private const string FamilyQuery = """
  $ErrorActionPreference = 'Stop'
  [Console]::OutputEncoding = [Text.Encoding]::UTF8
  foreach ($package in (Get-AppxPackage)) {
    if (!$package.IsFramework -and !$package.IsResourcePackage -and
        !$package.NonRemovable -and $package.SignatureKind -eq 'Store') {
      [Console]::WriteLine($package.PackageFamilyName)
    }
  }
  """;

 private const string FallbackQuery = """
  $ErrorActionPreference = 'Stop'
  [Console]::OutputEncoding = [Text.Encoding]::UTF8
  $entries = @(Get-StartApps | Where-Object { $_.AppID.Contains('!') } | Select-Object Name, AppID)
  ConvertTo-Json -InputObject $entries -Compress
  """;

 internal sealed record Entry(string Name, string AppID);
 private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);

 internal static async Task<List<InstalledApp>> ReadAsync(List<string> warnings)
 {
  using var deadline = new CancellationTokenSource(Timeout);
  try
  {
   var shell = AuditService.RunOnStaAsync(ReadAppsFolder, background: true);
   var output = await QueryAsync(FamilyQuery, deadline.Token).ConfigureAwait(false);
   var families = output.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
   if (families.Length == 0) return [];
   List<Entry> entries;
   try
   {
    entries = await shell.WaitAsync(deadline.Token).ConfigureAwait(false);
    if (entries.Count == 0) throw new InvalidOperationException("Windows returned no packaged app identities.");
   }
   catch (Exception ex) when (ex is not OperationCanceledException)
   {
    var fallback = await QueryAsync(FallbackQuery, deadline.Token).ConfigureAwait(false);
    entries = JsonSerializer.Deserialize<List<Entry>>(fallback) ?? [];
   }
   return SelectApps(entries, families);
  }
  catch (OperationCanceledException)
  {
   warnings.Add("Store app scan timed out. Installed desktop apps are still shown.");
  }
  catch (Exception ex)
  {
   warnings.Add("Store app scan unavailable. " + ex.Message);
  }
  return [];
 }

 internal static List<InstalledApp> SelectApps(IEnumerable<Entry> entries, IEnumerable<string> families)
 {
  var allowed = new HashSet<string>(families, StringComparer.OrdinalIgnoreCase);
  var apps = new List<InstalledApp>();
  foreach (var item in entries)
  {
   if (string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrEmpty(item.AppID)) continue;
   var separator = item.AppID.IndexOf('!');
   if (separator <= 0 || separator == item.AppID.Length - 1 || !allowed.Contains(item.AppID[..separator])) continue;
   apps.Add(new(item.Name, "", "", "", "Microsoft Store", item.AppID));
  }
  return apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
 }

 private static List<Entry> ReadAppsFolder()
 {
  // Same Windows namespace as Get-StartApps. Avoid fetching localized names
  // and constructing PowerShell objects for every unpackaged desktop app.
  var entries = new List<Entry>();
  object? shell = null, folder = null, items = null;
  try
  {
   shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
   folder = ((dynamic)shell!).NameSpace("shell:AppsFolder");
   items = ((dynamic)folder!).Items();
   foreach (object item in (dynamic)items!)
   {
    try
    {
     string? id = ((dynamic)item).Path;
     if (id?.Contains('!') != true) continue;
     string? name = ((dynamic)item).Name;
     if (!string.IsNullOrWhiteSpace(name)) entries.Add(new(name, id));
    }
    finally { Marshal.ReleaseComObject(item); }
   }
   return entries;
  }
  finally
  {
   if (items != null) Marshal.ReleaseComObject(items);
   if (folder != null) Marshal.ReleaseComObject(folder);
   if (shell != null) Marshal.ReleaseComObject(shell);
  }
 }

 private static async Task<string> QueryAsync(string script, CancellationToken token)
 {
  token.ThrowIfCancellationRequested();
  var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
  {
   UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
   RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
  };
  info.ArgumentList.Add("-NoProfile");
  info.ArgumentList.Add("-NonInteractive");
  info.ArgumentList.Add("-Command");
  info.ArgumentList.Add(script);
  using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start Windows PowerShell.");
  try
  {
   var stdout = process.StandardOutput.ReadToEndAsync(token);
   var stderr = process.StandardError.ReadToEndAsync(token);
   await process.WaitForExitAsync(token).ConfigureAwait(false);
   await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
   if (process.ExitCode != 0) throw new InvalidOperationException("Windows could not read the app inventory.");
   return await stdout.ConfigureAwait(false);
  }
  catch (OperationCanceledException)
  {
   try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
   catch (InvalidOperationException) { /* Process exited during cancellation. */ }
   throw;
  }
 }
}
