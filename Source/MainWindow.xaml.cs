using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace DesktopShortcutAudit;
public partial class MainWindow : Window
{
 private List<AppRow> rows = [];
 private List<string> warnings = [];
 private ListCollectionView? view;
 private bool changingSelection;
 private string search = "";
 private int filterIndex;
 private bool busy;
 public MainWindow() { InitializeComponent(); SidebarDesktop.Text = AuditService.DesktopPath; Loaded += async (_,_) => await ScanAsync(); }
 private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();
 private void SetBusy(bool value)
 {
  busy = value; ScanButton.IsEnabled = !value; AppsGrid.IsEnabled = !value;
  SelectMissingButton.IsEnabled = !value; ClearSelectionButton.IsEnabled = !value;
  BusyProgress.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
  UpdateSelection();
 }
 private async Task ScanAsync()
 {
  if(busy) return;
  SetBusy(true); StatusText.Text = "Scanning installed apps, Start Menu, Store apps, and both desktops…";
  try
  {
   var scan = await AuditService.RunOnStaAsync(() => new AuditService().Scan());
   foreach (var row in rows) row.PropertyChanged -= RowChanged;
   rows = scan.Apps; warnings = scan.Warnings;
   foreach(var row in rows) row.PropertyChanged += RowChanged;
   view = new ListCollectionView(rows);
   view.Filter = Filter;
   AppsGrid.ItemsSource = view;
   WarningsButton.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
   UpdateCounts();
   StatusText.Text = $"Audit complete · {rows.Count} apps · {DateTime.Now:t}" + (warnings.Count > 0 ? $" · {warnings.Count} scan notes" : "");
  }
  catch(Exception ex) { StatusText.Text = "Audit failed. " + ex.Message; }
  finally { SetBusy(false); }
 }
 private bool Filter(object item)
 {
  var row = (AppRow)item;
  if(search.Length > 0 && !row.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) && !row.Publisher.Contains(search, StringComparison.CurrentCultureIgnoreCase)) return false;
  return filterIndex switch { 1 => row.CanAdd, 2 => row.HasShortcut, 3 => !row.HasShortcut && !row.CanAdd, _ => true };
 }
 private void Filter_Changed(object sender, RoutedEventArgs e)
 {
  search = SearchBox?.Text.Trim() ?? "";
  filterIndex = StatusFilter?.SelectedIndex ?? 0;
  if(view == null) return;
  view.Refresh(); UpdateEmpty(); UpdateSelection();
 }
 private void UpdateEmpty()
 {
  if(view == null) return;
  EmptyPanel.Visibility = view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
  VisibleCount.Text = $"{view.Count} shown";
 }
 private void RowChanged(object? sender, PropertyChangedEventArgs e)
 {
  if (!changingSelection && !busy && e.PropertyName == nameof(AppRow.IsSelected)) UpdateSelection();
 }
 private IEnumerable<AppRow> VisibleRows => view?.Cast<AppRow>() ?? Enumerable.Empty<AppRow>();
 private void UpdateSelection()
 {
  if(AddSelectedButton == null) return;
  var count = VisibleRows.Count(r => r.IsSelected && r.CanAdd);
  AddSelectedButton.Content = $"Add selected ({count})"; AddSelectedButton.IsEnabled = !busy && count > 0;
 }
 private void UpdateCounts()
 {
  TotalCount.Text = rows.Count.ToString(); PresentCount.Text = rows.Count(r => r.HasShortcut).ToString(); MissingCount.Text = rows.Count(r => r.CanAdd).ToString();
  UpdateEmpty();
 }
 private void SelectMissing_Click(object sender, RoutedEventArgs e)
 {
  if(busy) return;
  var visible = VisibleRows.Where(r => r.CanAdd).ToList();
  SetSelection(visible, !visible.All(r => r.IsSelected));
 }
 private void SetSelection(IEnumerable<AppRow> items, bool value)
 {
  changingSelection = true;
  try { foreach (var row in items) row.IsSelected = value; }
  finally { changingSelection = false; UpdateSelection(); }
 }
 private async void AddOne_Click(object sender, RoutedEventArgs e) { if(((Button)sender).Tag is AppRow row) await AddRows([row]); }
 private async void AddSelected_Click(object sender, RoutedEventArgs e) => await AddRows(VisibleRows.Where(r => r.IsSelected && r.CanAdd).ToList());
 private async Task AddRows(List<AppRow> selected)
 {
  if(busy || selected.Count == 0) return;
  SetBusy(true); StatusText.Text = $"Adding {selected.Count} shortcut(s)…";
  try
  {
   var (result, matches) = await AuditService.RunOnStaAsync<(BatchResult, List<string>[]?)>(() =>
   {
    var batch = new AuditService().AddShortcuts(selected);
    if (batch.Desktop == null) return (batch, null);
    var matcher = new DesktopMatcher(batch.Desktop);
    var links = rows.Select(r => matcher.Find(r.Launchers, r.IconTarget)).ToArray();
    return (batch, links);
   });
   if (matches != null)
   {
    for (int i = 0; i < rows.Count; i++) rows[i].UpdateDesktopLinks(matches[i]);
    view?.Refresh();
    UpdateCounts();
    ShowDetails();
   }
   StatusText.Text = $"{result.Added} added · {result.AlreadyPresent} already present" +
    (result.Errors.Count > 0 ? $" · {result.Errors.Count} issues" : " · Desktop updated");
   if (result.Errors.Count > 0)
    MessageBox.Show(this, string.Join("\n\n", result.Errors), "Shortcut update", MessageBoxButton.OK, MessageBoxImage.Warning);
  }
  catch (Exception ex) { StatusText.Text = "Shortcut update failed. " + ex.Message; }
  finally { SetBusy(false); }
 }
 private void AppsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowDetails();
 private void ShowDetails()
 {
  if(DetailsText == null) return;
  DetailsHeading.Text = AppsGrid.SelectedItem is AppRow selected ? selected.Name : "Application details";
  DetailsText.Text = AppsGrid.SelectedItem is AppRow row ? $"Launch source: {row.SourceSummary}\nDesktop: {row.DesktopSummary}" : "Select an application to view its launch source and desktop shortcuts.";
 }
 private void OpenDesktop_Click(object sender, RoutedEventArgs e)
 {
  try { Process.Start(new ProcessStartInfo(AuditService.DesktopPath) { UseShellExecute = true }); }
  catch(Exception ex) { MessageBox.Show(this, ex.Message, "Could not open desktop"); }
 }
 private void Warnings_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this, string.Join("\n\n", warnings), "Scan notes", MessageBoxButton.OK, MessageBoxImage.Information);
 private void Exit_Click(object sender, RoutedEventArgs e) => Close();
 private void Find_Click(object sender, RoutedEventArgs e) { SearchBox.Focus(); SearchBox.SelectAll(); }
 private void ClearSelection_Click(object sender, RoutedEventArgs e)
 {
  if(busy) return;
  SetSelection(rows, false);
 }
 private void Details_Click(object sender, RoutedEventArgs e) => DetailsPane.Visibility = DetailsMenu.IsChecked ? Visibility.Visible : Visibility.Collapsed;
 private void About_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this, $"Desktop Shortcut Audit\nVersion {typeof(App).Assembly.GetName().Version?.ToString(2)}\n\nAudit installed applications and add missing desktop shortcuts.\n\nChecks your personal and Public desktops. Known Windows components and helper tools are filtered out. All processing stays on this PC.", "About Desktop Shortcut Audit", MessageBoxButton.OK, MessageBoxImage.Information);
 private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
 {
  if(e.Key == Key.F5) { e.Handled = true; await ScanAsync(); }
  else if(e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; SearchBox.Focus(); SearchBox.SelectAll(); }
  else if(e.Key == Key.Escape && SearchBox.IsKeyboardFocusWithin) { e.Handled = true; SearchBox.Clear(); }
 }
}
