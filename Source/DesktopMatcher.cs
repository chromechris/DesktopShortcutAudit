namespace DesktopShortcutAudit;

// One snapshot per scan or refresh. Never carry an old match into a new snapshot.
internal sealed class DesktopMatcher(IReadOnlyList<LaunchLink> desktop)
{
 private readonly Dictionary<string, long> sizes = new(StringComparer.OrdinalIgnoreCase);

 public List<string> Find(List<LaunchLink> launchers, string iconTarget = "")
 {
  var matches = new List<string>();
  foreach (var shortcut in desktop)
  {
   if (launchers.Count == 0)
   {
    if (iconTarget.Length > 0 && shortcut.Arguments.Length == 0 &&
        iconTarget.Equals(shortcut.Target, StringComparison.OrdinalIgnoreCase))
     matches.Add(shortcut.Path);
    continue;
   }
   foreach (var launcher in launchers)
   {
    if (!Matching.SameLaunch(launcher, shortcut, sizes)) continue;
    matches.Add(shortcut.Path);
    break;
   }
  }
  return matches;
 }
}
