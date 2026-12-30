using System.IO;
using System.Text.Json;
using System.Windows;

namespace DesktopShortcutAudit;
public partial class App : Application
{
 protected override void OnStartup(StartupEventArgs e)
 {
  base.OnStartup(e);
  try
  {
   if (e.Args.Length == 2 && e.Args[0] == "--self-test")
   {
    var result = SelfTests.Run();
    File.WriteAllText(e.Args[1], result);
    Shutdown(result.Contains("FAIL:") ? 1 : 0);
    return;
   }
   if (e.Args.Length == 2 && e.Args[0] == "--audit-json")
   {
    var scan = new AuditService().Scan();
    File.WriteAllText(e.Args[1], JsonSerializer.Serialize(scan, new JsonSerializerOptions { WriteIndented = true }));
    Shutdown();
    return;
   }
   new MainWindow().Show();
  }
  catch (Exception ex)
  {
   MessageBox.Show(ex.Message, "Desktop Shortcut Audit", MessageBoxButton.OK, MessageBoxImage.Error);
   Shutdown(1);
  }
 }
}
