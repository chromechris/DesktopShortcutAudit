using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace DesktopShortcutAudit;
public sealed class AuditService
{
 public static string DesktopPath => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
 public static Task<T> RunOnStaAsync<T>(Func<T> action, bool background = false)
 {
  var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
  var thread = new Thread(() =>
  {
   try { completion.SetResult(action()); }
   catch (Exception ex) { completion.SetException(ex); }
  });
  thread.IsBackground = background;
  thread.SetApartmentState(ApartmentState.STA);
  thread.Start();
  return completion.Task;
 }
 public ScanResult Scan()
 {
  // Keep the Start Menu and desktop on one STA because WScript can reuse a shell object.
  var storeWarnings = new List<string>();
  var store = StoreInventory.ReadAsync(storeWarnings);
  var warnings = new List<string>();
  var apps = ReadRegistry(warnings);
  var start = ReadLinks(new[] { Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms) }, true, warnings)
   .Where(l => !Matching.IsUtility(l.Name) && !Matching.IsComponent(l.Name) && !Matching.IsWindowsApp(l.Name) && Matching.IsAppLauncher(l)).ToList();
  var desktop = ReadDesktop(warnings);
  apps.AddRange(store.GetAwaiter().GetResult());
  warnings.AddRange(storeWarnings);
  var candidates = apps.Where(a => !Matching.IsComponent(a.Name) && !Matching.IsUtility(a.Name) && !Matching.IsWindowsApp(a.Name) && !Matching.IsKnownInbox(a.Name))
   .GroupBy(a => Matching.AppNameKey(a.Name))
   .Select(g => (Key: g.Key, App: g.FirstOrDefault(a => a.AppId.Length > 0) ?? g.First()))
   .ToArray();
  var assigned = candidates.ToDictionary(a => a.App, _ => new List<LaunchLink>());
  var unmatched = new List<LaunchLink>();
  foreach (var link in start)
  {
   var match = BestMatch(candidates, link);
   if (match == null) unmatched.Add(link);
   else assigned[match].Add(link);
  }
  var rows = new List<AppRow>();
  var desktopMatches = new DesktopMatcher(desktop);
  foreach (var (_, app) in candidates)
  {
   var launchers = assigned[app];
   if (launchers.Count > 1)
   {
    var name = Matching.Normalize(app.Name);
    launchers = launchers.OrderByDescending(l => Matching.Normalize(l.Name) == name).ThenBy(l => l.Name.Length).ToList();
   }
   if (app.AppId.Length > 0 && launchers.Count == 0)
    launchers.Add(new("", app.Name, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "shell:AppsFolder\\" + app.AppId, app.AppId));
   // DisplayIcon is not a reliable launcher: never fabricate a shortcut from an uninstall record.
   var existing = desktopMatches.Find(launchers, app.IconTarget);
   rows.Add(new() { Name = app.Name, Publisher = app.Publisher, Origin = app.Origin, Launchers = launchers, DesktopLinks = existing, IconTarget = app.IconTarget });
  }
  foreach (var group in unmatched.GroupBy(l => Matching.Normalize(l.Name)))
  {
   var links = group.ToList();
   rows.Add(new() { Name = links[0].Name, Origin = "Start Menu", Launchers = links, DesktopLinks = desktopMatches.Find(links) });
  }
  return new(rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList(), warnings, DesktopPath);
 }
 internal static InstalledApp? BestMatch((string Key, InstalledApp App)[] candidates, LaunchLink link)
 {
  string key = Matching.AppNameKey(link.Name);
  int bestScore = 0;
  InstalledApp? best = null;
  foreach (var (name, app) in candidates)
  {
   int score = Matching.Score(app, name, link, key);
   if (score > bestScore)
   {
    bestScore = score;
    best = app;
   }
   else if (score == bestScore) best = null; // Never pick arbitrarily on a tie.
  }
  return best;
 }
 private static List<InstalledApp> ReadRegistry(List<string> warnings)
 {
  var result = new List<InstalledApp>();
  foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
  foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
  {
   try
   {
    using var root = RegistryKey.OpenBaseKey(hive, view);
    using var uninstall = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
    if (uninstall == null) continue;
    foreach (var name in uninstall.GetSubKeyNames())
    {
     try
     {
      using var key = uninstall.OpenSubKey(name); if(key == null) continue;
      string Value(string n) => key.GetValue(n)?.ToString()?.Trim() ?? "";
      var display = Value("DisplayName");
      if (display.Length == 0 || Value("SystemComponent") == "1" || Value("ParentKeyName").Length > 0 || Value("ReleaseType").Contains("Update", StringComparison.OrdinalIgnoreCase)) continue;
      var icon = Environment.ExpandEnvironmentVariables(Value("DisplayIcon"));
      icon = Regex.Replace(icon, @",\s*-?\d+\s*$", "").Trim('"');
      if (!icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) icon = "";
      result.Add(new(display, Value("Publisher"), Environment.ExpandEnvironmentVariables(Value("InstallLocation")).Trim('"').TrimEnd('\\'), icon, hive == RegistryHive.CurrentUser ? "Installed · this user" : "Installed · this PC"));
     }
     catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { warnings.Add("Could not read installed-app entry: " + name); }
    }
   }
   catch(Exception ex) { warnings.Add("Installed apps (" + hive + ", " + view + "): " + ex.Message); }
  }
  return result;
 }
 private static string[] DesktopFolders() => [DesktopPath, Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)];
 public static List<LaunchLink> ReadDesktop(List<string> warnings) => ReadLinks(DesktopFolders(), false, warnings);
 public static List<LaunchLink> ReadLinks(IEnumerable<string> roots, bool recurse, List<string> warnings) =>
  ReadFolderLinks(roots, recurse, warnings, null);

 // Only reused during a single Add operation. Enumerate both folders before every
 // copy so other apps' newly added, removed and changed links are picked up.
 internal sealed class DesktopCache
 {
  private readonly Dictionary<string,(long Size, DateTime Created, DateTime Written, LaunchLink Link)> links = new(StringComparer.OrdinalIgnoreCase);

  public LaunchLink? Lookup(FileInfo file) =>
   links.TryGetValue(file.FullName, out var entry) && entry.Size == file.Length &&
   entry.Created == file.CreationTimeUtc && entry.Written == file.LastWriteTimeUtc ? entry.Link : null;

  public void Remember(FileInfo file, LaunchLink link) =>
   links[file.FullName] = (file.Length, file.CreationTimeUtc, file.LastWriteTimeUtc, link);

  public List<LaunchLink> Read(string[] roots)
  {
   var warnings = new List<string>();
   var current = ReadFolderLinks(roots, false, warnings, this);
   if (warnings.Count != 0) throw new IOException("Cannot safely check existing shortcuts. " + warnings[0]);
   return current;
  }
 }

 private static List<LaunchLink> ReadFolderLinks(IEnumerable<string> roots, bool recurse, List<string> warnings, DesktopCache? cache)
 {
  var result = new List<LaunchLink>();
  object? shellObject = null;
  try
  {
   foreach(var root in roots.Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
   {
    if (!Directory.Exists(root)) continue;
    try
    {
     foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = recurse, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint }))
     {
      var path = file.FullName;
      var ext = Path.GetExtension(path).ToLowerInvariant(); if (ext != ".lnk" && ext != ".url") continue;
      try
      {
       if (cache?.Lookup(file) is LaunchLink cached)
       {
        result.Add(cached);
        continue;
       }
       if (ext == ".url")
       {
        var url = File.ReadLines(path).FirstOrDefault(l => l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))?[4..] ?? "";
        if (url.Length > 0)
        {
         var parsed = new LaunchLink(path, Path.GetFileNameWithoutExtension(path), url, "");
         result.Add(parsed);
         cache?.Remember(file, parsed);
        }
        continue;
       }
       object? linkObject = null;
       try
       {
        shellObject ??= Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
        linkObject = ((dynamic)shellObject!).CreateShortcut(path); dynamic link = linkObject;
        string target = link.TargetPath ?? ""; string args = link.Arguments ?? "";
        string appId = args.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase) ? args[17..].Trim('"') : "";
        if (target.Length == 0) appId = ReadAppId(path);
        var parsed = new LaunchLink(path, Path.GetFileNameWithoutExtension(path), Environment.ExpandEnvironmentVariables(target), args, appId);
        result.Add(parsed);
        cache?.Remember(file, parsed);
       }
       finally { if(linkObject != null) Marshal.ReleaseComObject(linkObject); }
      }
      catch(Exception ex) { warnings.Add("Could not inspect " + Path.GetFileName(path) + ": " + ex.Message); }
     }
    }
    catch(Exception ex) { warnings.Add("Could not finish reading " + root + ": " + ex.Message); }
   }
  }
  finally { if(shellObject != null) Marshal.ReleaseComObject(shellObject); }
  return result;
 }
 private static string ReadAppId(string path)
 {
  object? shell = null, folder = null, item = null;
  try
  {
   shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
   folder = ((dynamic)shell!).NameSpace(Path.GetDirectoryName(path));
   item = ((dynamic)folder!).ParseName(Path.GetFileName(path));
   return ((dynamic)item!).ExtendedProperty("System.AppUserModel.ID")?.ToString() ?? "";
  }
  catch { return ""; }
  finally { foreach(var obj in new[] { item, folder, shell }) if(obj != null) Marshal.ReleaseComObject(obj); }
 }
 public BatchResult AddShortcuts(IReadOnlyList<AppRow> selected, string? destination = null)
 {
  var folder = destination ?? DesktopPath;
  if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Desktop folder is unavailable: " + folder);
  string[] roots = destination == null ? DesktopFolders() : [folder];
  var cache = new DesktopCache();
  var errors = new List<string>();
  int added = 0, already = 0;
  foreach (var row in selected)
  {
   List<LaunchLink> current;
   try { current = cache.Read(roots); }
   catch (IOException ex)
   {
    errors.Add(ex.Message + " Stopped before adding " + row.Name + ". Refresh the audit to retry.");
    return new(added, already, errors, null);
   }
   if (new DesktopMatcher(current).Find(row.Launchers).Count != 0)
   {
    already++;
    continue;
   }
   try
   {
    CopyLauncher(row, folder);
    added++;
   }
   catch (Exception ex) { errors.Add(row.Name + ": " + ex.Message); }
  }
  try { return new(added, already, errors, cache.Read(roots)); }
  catch (IOException ex)
  {
   errors.Add(ex.Message + " Refresh the audit to update shortcut status.");
   return new(added, already, errors, null);
  }
 }

 private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();
 private static void CopyLauncher(AppRow row, string folder)
 {
  var source = row.Launchers.FirstOrDefault() ?? throw new InvalidOperationException("No launcher available.");
  string fileName = string.Concat(row.Name.Select(c => InvalidChars.Contains(c) ? '_' : c)).Trim().TrimEnd('.');
  if (fileName.Length > 100) fileName = fileName[..100];
  if (fileName.Length == 0) fileName = "App";
  if (Regex.IsMatch(fileName, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])($|\.)", RegexOptions.IgnoreCase)) fileName = "_" + fileName;
  var extension = source.Path.Length > 0 ? Path.GetExtension(source.Path) : ".lnk";
  string? temporary = null;
  try
  {
   if (source.Path.Length == 0)
   {
    if(source.AppId.Length == 0) throw new InvalidOperationException("No app launch identity available.");
    temporary = Path.Combine(Path.GetTempPath(), "DesktopShortcutAudit-" + Guid.NewGuid() + ".lnk");
    CreateLink(temporary, source.Target, source.Arguments);
   }
   for(int i = 1; i < 1000; i++)
   {
    var path = Path.Combine(folder, fileName + (i == 1 ? "" : $" ({i})") + extension);
    try { File.Copy(temporary ?? source.Path, path, false); return; }
    catch(IOException) when(File.Exists(path)) { }
   }
   throw new IOException("Could not choose an unused shortcut name.");
  }
  finally { if(temporary != null && File.Exists(temporary)) File.Delete(temporary); }
 }
 internal static void CreateLink(string path, string target, string arguments)
 {
  object? shell = null, shortcut = null;
  try
  {
   shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
   shortcut = ((dynamic)shell!).CreateShortcut(path);
   dynamic link = shortcut; link.TargetPath = target; link.Arguments = arguments; link.Save();
  }
  finally { if(shortcut != null) Marshal.ReleaseComObject(shortcut); if(shell != null) Marshal.ReleaseComObject(shell); }
 }
}
