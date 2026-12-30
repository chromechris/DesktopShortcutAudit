using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace DesktopShortcutAudit;
public sealed record LaunchLink(string Path, string Name, string Target, string Arguments, string AppId = "");
public sealed record InstalledApp(string Name, string Publisher, string InstallLocation, string IconTarget, string Origin, string AppId = "");
public sealed record ScanResult(List<AppRow> Apps, List<string> Warnings, string DesktopPath);
public sealed record BatchResult(int Added, int AlreadyPresent, List<string> Errors, List<LaunchLink>? Desktop);
public sealed class AppRow : INotifyPropertyChanged
{
 public required string Name { get; init; }
 public string Publisher { get; init; } = "";
 public string Origin { get; init; } = "";
 public List<LaunchLink> Launchers { get; init; } = [];
 internal string IconTarget { get; init; } = "";
 public List<string> DesktopLinks { get; set; } = [];
 public bool HasShortcut => DesktopLinks.Count > 0;
 public bool CanAdd => !HasShortcut && Launchers.Count > 0;
 public string Status => HasShortcut ? "On desktop" : CanAdd ? "Missing shortcut" : "No launcher found";
 public string StatusColor => HasShortcut ? "#087B66" : CanAdd ? "#9D6415" : "#667788";
 public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";
 public string Detail => string.IsNullOrEmpty(Publisher) ? Origin : Publisher + "  ·  " + Origin;
 public string SourceSummary => Launchers.Count == 0 ? "No safe launch target was found. This may be a background app or an app without a Start Menu entry." : string.Join("\n", Launchers.Select(l => l.Path.Length > 0 ? l.Path : "Windows app: " + l.AppId));
 public string DesktopSummary => HasShortcut ? string.Join("\n", DesktopLinks) : "No matching shortcut in your personal or Public desktop folder.";
 private bool selected;
 public bool IsSelected
 {
  get => selected;
  set
  {
   if (selected == value) return;
   selected = value;
   Changed();
  }
 }
 public event PropertyChangedEventHandler? PropertyChanged;
 private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
 public void UpdateDesktopLinks(List<string> links)
 {
  if (DesktopLinks.SequenceEqual(links)) return;
  DesktopLinks = links;
  if (HasShortcut) IsSelected = false;
  Changed(nameof(DesktopLinks));
  Changed(nameof(HasShortcut));
  Changed(nameof(CanAdd));
  Changed(nameof(Status));
  Changed(nameof(StatusColor));
  Changed(nameof(DesktopSummary));
 }
}
public static class Matching
{
 public static string Normalize(string value) => Regex.Replace(value.ToLowerInvariant(), @"[^\p{L}\p{Nd}]", "");
 public static string AppNameKey(string value) => Normalize(Regex.Replace(Regex.Replace(value, @"\s*\((64-bit|32-bit|x64|x86|User)\)", "", RegexOptions.IgnoreCase), @"^(Microsoft|Autodesk)\s+", "", RegexOptions.IgnoreCase));
 public static bool SameLaunch(LaunchLink a, LaunchLink b) => SameLaunch(a, b, null);

 internal static bool SameLaunch(LaunchLink a, LaunchLink b, Dictionary<string, long>? sizes)
 {
  if (a.AppId.Length > 0 && b.AppId.Length > 0) return a.AppId.Equals(b.AppId, StringComparison.OrdinalIgnoreCase);
  if (a.Target.Length > 0 && b.Target.Length > 0)
   return a.Target.TrimEnd('\\').Equals(b.Target.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) && a.Arguments.Trim().Equals(b.Arguments.Trim(), StringComparison.Ordinal);
  // Opaque/advertised shell links have no exposed target. Compare the actual files, never their names.
  if (a.Path.Length == 0 || b.Path.Length == 0) return false;
  try
  {
   if (Length(a.Path) != Length(b.Path)) return false;
   using var left = File.OpenRead(a.Path);
   using var right = File.OpenRead(b.Path);
   Span<byte> x = stackalloc byte[4096];
   Span<byte> y = stackalloc byte[4096];
   int size;
   while ((size = left.ReadAtLeast(x, x.Length, false)) != 0)
   {
    if (right.ReadAtLeast(y, size, false) != size || !x[..size].SequenceEqual(y[..size])) return false;
   }
   return right.ReadByte() == -1;
  }
  catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }

  long Length(string path)
  {
   if (sizes != null && sizes.TryGetValue(path, out long cached)) return cached;
   var size = new FileInfo(path).Length;
   if (sizes != null) sizes[path] = size;
   return size;
  }
 }
 public static bool Under(string file, string folder)
 {
  if (folder.Length <= 3) return false;
  var prefix = folder.AsSpan().TrimEnd('\\');
  return file.Length > prefix.Length && file[prefix.Length] == '\\' &&
         file.AsSpan().StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
 }
 public static int Score(InstalledApp app, LaunchLink link) =>
  Score(app, AppNameKey(app.Name), link, AppNameKey(link.Name));

 internal static int Score(InstalledApp app, string n, LaunchLink link, string l)
 {
  if (app.AppId.Length > 0 && app.AppId.Equals(link.AppId, StringComparison.OrdinalIgnoreCase)) return 120;
  if (n == l && n.Length > 0) return 100;
  if (app.IconTarget.Length > 0 && app.IconTarget.Equals(link.Target, StringComparison.OrdinalIgnoreCase)) return 95;
  if (Under(link.Target, app.InstallLocation)) return 85;
  if (Math.Min(n.Length, l.Length) >= 6 && (double)Math.Min(n.Length,l.Length)/Math.Max(n.Length,l.Length) > .72 && (n.StartsWith(l) || l.StartsWith(n))) return 65;
  return 0;
 }
 public static bool IsUtility(string name) => Regex.IsMatch(name, @"(?ix)(^|[\s_\-])(uninstall(er)?|readme|help|documentation|release\s*notes|license|diagnostics?|updater?|troubleshooter|user\s+guide|check\s+for\s+updates)([\s_\-]|$)|^\$McReboot|^About\s+Java$|^Install\s+Additional\s+Tools");
 public static bool IsComponent(string name) => Regex.IsMatch(name, @"(?ix)(redistributable|\bruntime\b|\bSDK\b|\bdriver\b|\bhotfix\b|^update\s+for\b|^security\s+update\b|\btargeting\s+pack\b|\bhost\s+fx\b|\bhost\s*-|\bhost\s*\(x|\bapphost\s+pack\b|\bwindows\s+desktop\s+targeting\b|\bwindows\s+software\s+development\b|\bshared\s+framework\b|\bdevelopment\s+kit\b|\b(genuine|maintenance|vantage)\s+service\b|\bweb\s+plugins?\b|\bmeeting\s+add-in\b|\bSystem\s+CLR\s+Types\b|\bApplication\s+Compatibility\s+Fix\b|^vs_|^UXP\s+WebView|^NVIDIA\s+PhysX|^Epic\s+Online\s+Services$|^AntiCheatExpert$|^Python\s+Launcher$|^NordUpdater$|^Autodesk\s+(Featured\s+Apps|Save\s+to\s+Web|App\s+Manager)|^AutoCAD\s+Open\s+in\s+Desktop|\bProvisioning\s+Utility$|\bConfig\s+Installer$)");
 public static bool IsKnownInbox(string name) => Regex.IsMatch(name, @"(?ix)^(Administrative\s+Tools|Windows\s+(Defender.*|Media\s+Player.*|PowerShell.*|App\s+Cert\s+Kit)|Terminal|Calendar|Mail|News|Mixed\s+Reality\s+Portal|Movies\s*&\s*TV|Copilot|Microsoft\s+365\s+Copilot|Microsoft\s+Clipchamp)$");
 public static bool IsAppLauncher(LaunchLink link)
 {
  if (IsKnownInbox(link.Name)) return false;
  if (link.Path.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
   return !link.Target.StartsWith("http:", StringComparison.OrdinalIgnoreCase) && !link.Target.StartsWith("https:", StringComparison.OrdinalIgnoreCase) && !link.Target.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
  if (link.Target.Length == 0) return true;
  var extension = System.IO.Path.GetExtension(link.Target).ToLowerInvariant();
  if (extension is not (".exe" or ".com" or ".cmd" or ".bat")) return false;
  var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
  if (Under(link.Target, windows))
   return new[] { "explorer.exe", "wsl.exe", "cmd.exe", "powershell.exe" }.Contains(System.IO.Path.GetFileName(link.Target), StringComparer.OrdinalIgnoreCase);
  return true;
 }
 public static bool IsWindowsApp(string name) => Regex.IsMatch(name, @"(?ix)^(windows\s+(tools|security|powershell|terminal|backup|media\s+player)|command\s+prompt|control\s+panel|file\s+explorer|task\s+manager|registry\s+editor|remote\s+desktop\s+connection|run|settings|services|system\s+configuration|character\s+map|disk\s+cleanup|defragment.*|resource\s+monitor|event\s+viewer|component\s+services|computer\s+management|recovery\s+drive|steps\s+recorder|snipping\s+tool|notepad|paint|calculator|magnifier|narrator|on.screen\s+keyboard|quick\s+assist|media\s+player|clock|camera|photos|weather|feedback\s+hub|get\s+help|microsoft\s+store|phone\s+link|sticky\s+notes|sound\s+recorder|voice\s+recorder|maps|tips|solitaire.*|game\s+bar)$");
}
