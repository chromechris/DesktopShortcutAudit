using System.IO;

namespace DesktopShortcutAudit;
internal static class SelfTests
{
 public static string Run()
 {
  var log = new List<string>();
  void Check(string name, bool pass) => log.Add((pass ? "PASS: " : "FAIL: ") + name);
  var root = Path.Combine(Path.GetTempPath(), "DesktopShortcutAudit-tests-" + Guid.NewGuid());
  Directory.CreateDirectory(root);
  try
  {
   var sourceFolder = Directory.CreateDirectory(Path.Combine(root, "Start Menu")).FullName;
   var desktop = Directory.CreateDirectory(Path.Combine(root, "Desktop")).FullName;
   var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");
   var source = Path.Combine(sourceFolder, "Test App.lnk");
   AuditService.CreateLink(source, exe, "\"C:\\A file.txt\"");
   var warnings = new List<string>();
   var link = AuditService.ReadLinks([sourceFolder], false, warnings).Single();
   Check("Read .lnk launch target and quoted arguments", link.Target.Equals(exe, StringComparison.OrdinalIgnoreCase) && link.Arguments == "\"C:\\A file.txt\"" && warnings.Count == 0);
   var row = new AppRow { Name = "Test App", Launchers = [link] };
   var service = new AuditService();
   string Add(AppRow item)
   {
    var result = service.AddShortcuts([item], desktop);
    if (result.Added != 1 || result.Errors.Count != 0) throw new Exception(string.Join(" ", result.Errors));
    return new DesktopMatcher(result.Desktop!).Find(item.Launchers).Single();
   }
   var first = Add(row);
   Check("Copy shortcut to isolated desktop", File.Exists(first) && File.ReadAllBytes(first).SequenceEqual(File.ReadAllBytes(source)));
   File.Move(first, Path.Combine(desktop, "Renamed by user.lnk"));
   Check("Detect renamed desktop shortcut", service.AddShortcuts([row], desktop).AlreadyPresent == 1 && Directory.GetFiles(desktop).Length == 1);
   var differentArgs = new LaunchLink("", "Test App", exe, "other.txt");
   Check("Do not conflate different launch arguments", !Matching.SameLaunch(link, differentArgs));
   Check("Do not match names with different targets", !Matching.SameLaunch(link, link with { Target = @"C:\Other\app.exe" }));
   Check("Install directory match respects boundaries", Matching.Under(@"C:\Apps\App\bin\app.exe", @"C:\Apps\App") && !Matching.Under(@"C:\Apps\Apple\app.exe", @"C:\Apps\App"));
   var secondSource = Path.Combine(sourceFolder,"Second.lnk"); AuditService.CreateLink(secondSource, exe,"second.txt");
   var secondLink = AuditService.ReadLinks([sourceFolder],false,[]).Single(l => l.Path == secondSource);
   var collision = Path.Combine(desktop,"Collision.lnk"); File.WriteAllText(collision,"keep this existing file");
   var secondRow = new AppRow { Name="Collision", Launchers=[secondLink] };
   var second = Add(secondRow);
   Check("Never overwrite an existing desktop file", Path.GetFileName(second) == "Collision (2).lnk" && File.ReadAllText(collision) == "keep this existing file");
   var urlSource = Path.Combine(sourceFolder,"Game.url"); File.WriteAllText(urlSource,"[InternetShortcut]\r\nURL=steam://rungameid/123456\r\n");
   var game = AuditService.ReadLinks([sourceFolder],false,[]).Single(l => l.Path == urlSource);
   var urlOut = Add(new AppRow { Name="Game", Launchers=[game] });
   Check("Copy game URL launcher with protocol intact", urlOut.EndsWith(".url") && File.ReadAllText(urlOut).Contains("steam://rungameid/123456"));
   var appId = "Test.Package_123!App";
   var store = new AppRow { Name = "Store App", Launchers = [new("", "Store App", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "shell:AppsFolder\\" + appId, appId)] };
   var storeOut = Add(store);
   var storeLink = AuditService.ReadLinks([desktop],false,[]).Single(l => l.Path == storeOut);
   Check("Create and recognize Store app shortcut", storeLink.AppId == appId && Matching.SameLaunch(store.Launchers[0],storeLink));
   var unavailable = new AppRow { Name="Background service" };
   Check("No fabricated launcher for apps without one", !unavailable.CanAdd && unavailable.Status == "No launcher found");
   Check("Filter system components and helper shortcuts", Matching.IsComponent("Microsoft Visual C++ Redistributable") && Matching.IsUtility("Uninstall Example") && Matching.IsWindowsApp("Registry Editor") && !Matching.IsWindowsApp("Visual Studio Code"));
   Check("Keep third party Microsoft apps", !Matching.IsComponent("Microsoft Office") && !Matching.IsWindowsApp("Microsoft Teams"));
   Check("Match installer architecture labels to launchers", Matching.Score(new InstalledApp("Adobe Acrobat (64-bit)","Adobe","","",""),new LaunchLink("","Adobe Acrobat","","")) == 100);
   Check("Match vendor-prefixed installed app names", Matching.Score(new InstalledApp("Autodesk AutoCAD 2026 - English","Autodesk","","",""),new LaunchLink("","AutoCAD 2026 - English","","")) == 100);
   Check("Exclude documentation web links and Windows utilities", !Matching.IsAppLauncher(new("guide.url","Guide","https://example.test/guide","")) && !Matching.IsAppLauncher(new("firewall.lnk","Firewall",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"mmc.exe"),"")));
   var shared = new InstalledApp("Alpha","","",exe,"");
   var other = shared with { Name = "Beta" };
   var exact = shared with { Name = "Test App" };
   var identity = shared with { AppId = "Package!App" };
   Check("Leave tied executable matches unassigned", AuditService.BestMatch([("alpha",shared),("beta",other)], link) == null);
   Check("Resolve a tie when a stronger candidate appears", AuditService.BestMatch([("alpha",shared),("beta",other),("testapp",exact)],link) == exact);
   Check("Prefer explicit app identity over an exact name", AuditService.BestMatch([("testapp",exact),("alpha",identity)], link with { AppId = identity.AppId }) == identity);
   Check("Keep argument casing distinct", !Matching.SameLaunch(link, link with { Arguments = link.Arguments.ToLowerInvariant() }));
   var isolated = Directory.CreateDirectory(Path.Combine(root,"Batch")).FullName;
   var duplicate = new AppRow { Name="Alias", Launchers=[link] };
   var invalid = new AppRow { Name="Gone", Launchers=[link with { Path = Path.Combine(root,"gone.lnk"), Arguments = "gone" }] };
   var batch = service.AddShortcuts([row,duplicate,invalid,secondRow], isolated);
   Check("Skip duplicate launchers in a batch and continue after a missing source",
    batch.Added == 2 && batch.AlreadyPresent == 1 && batch.Errors.Count == 1 && batch.Desktop?.Count == 2);
   Check("Keep UI rows untouched until the scan completes", !row.HasShortcut && !secondRow.HasShortcut);
   var cache = new AuditService.DesktopCache();
   var original = cache.Read([isolated]).First(l => l.Name == row.Name);
   AuditService.CreateLink(original.Path, exe, "changed argument length");
   var reread = cache.Read([isolated]).First(l => l.Name == row.Name);
   Check("Notice an external shortcut edit during a batch", reread.Arguments == "changed argument length");
   File.Delete(original.Path);
   File.Copy(source, Path.Combine(isolated, "External.lnk"));
   var changed = cache.Read([isolated]);
   Check("Notice external additions and deletions", changed.Count == 2 && new DesktopMatcher(changed).Find([link]).Single().EndsWith("External.lnk"));
   var opaque = link with { Target = "" };
   Check("Match opaque shortcuts by exact file content", Matching.SameLaunch(opaque, changed.Single(l => l.Name == "External")) && !Matching.SameLaunch(opaque, secondLink));
   var events = 0;
   duplicate.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppRow.IsSelected)) events++; };
   duplicate.IsSelected = true;
   duplicate.IsSelected = true;
   duplicate.UpdateDesktopLinks([]);
   Check("Keep pending selections without redundant notifications", duplicate.IsSelected && events == 1);
   duplicate.UpdateDesktopLinks([original.Path]);
   Check("Clear selection if a shortcut is now present", !duplicate.IsSelected && !duplicate.CanAdd && events == 2);
   StoreInventory.Entry[] entries =
   [
    new("Éditeur", "Vendor.Suite_123!Edit"),
    new("Viewer", "VENDOR.SUITE_123!View"),
    new("Built in", "Other.System_456!App"),
    new("Similar", "Vendor.Suite_1234!App"),
    new("Malformed", "Vendor.Suite_123!"),
    new("Unpackaged", @"C:\Apps\Viewer.exe"),
    new("", "Vendor.Suite_123!Blank")
   ];
   var storeApps = StoreInventory.SelectApps(entries, ["vendor.suite_123", "Vendor.Suite_123"]);
   Check("Filter by complete Store package family and keep multiple app identities",
    storeApps.Count == 2 && storeApps.Any(a => a.AppId == "Vendor.Suite_123!Edit" && a.Name == "Éditeur")
    && storeApps.Any(a => a.AppId == "VENDOR.SUITE_123!View" && a.Name == "Viewer"));
   Check("Do not include packaged system entries when no families qualify",
    StoreInventory.SelectApps(entries, []).Count == 0);
   Check("Match Store shortcuts by identity even with a localized name",
    Matching.SameLaunch(storeLink, storeLink with { Name = "Raccourci", AppId = appId.ToLowerInvariant() })
    && !Matching.SameLaunch(storeLink, storeLink with { AppId = "Test.Package_123!Other" }));
  }
  catch(Exception ex) { log.Add("FAIL: Unhandled test exception: " + ex); }
  finally { Directory.Delete(root,true); }
  return string.Join(Environment.NewLine,log);
 }
}
