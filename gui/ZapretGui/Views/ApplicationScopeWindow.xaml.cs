using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ZapretGui.Core;

namespace ZapretGui.Views;

public partial class ApplicationScopeWindow : Window
{
    private readonly ObservableCollection<ScopeApplication> _applications = [];
    private bool _closed;
    internal bool ScopeEnabled { get; private set; }
    internal string[] SelectedPaths { get; private set; } = [];
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr process,int flags,StringBuilder name,ref int length);

    public ApplicationScopeWindow(bool enabled,IEnumerable<string> selected)
    {
        InitializeComponent();
        AllRadio.IsChecked = !enabled; SelectedRadio.IsChecked = enabled;
        foreach (var path in selected) TryAdd(path,true);
        Applications.ItemsSource = _applications;
        CollectionViewSource.GetDefaultView(_applications).Filter = item => item is ScopeApplication app &&
            (Search.Text.Length == 0 || app.Name.Contains(Search.Text,StringComparison.OrdinalIgnoreCase));
        SourceInitialized += (_,_) => NativeInterop.ApplyModernWindow(this);
        Closed += (_,_) => _closed = true;
        Loaded += OnLoaded;
    }
    private async void OnLoaded(object sender,RoutedEventArgs e)
    {
        var paths = await Task.Run(() =>
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var processes = Process.GetProcesses();
            foreach (var process in processes)
            {
                try
                {
                    if (found.Count >= 256 || process.MainWindowHandle == IntPtr.Zero) continue;
                    var path = new StringBuilder(4096);var length = path.Capacity;
                    if (QueryFullProcessImageName(process.Handle,0,path,ref length)) found.Add(path.ToString());
                }
                catch { }
                finally { process.Dispose(); }
            }
            return found.OrderBy(Path.GetFileName,StringComparer.OrdinalIgnoreCase).ToArray();
        });
        if (_closed) return;
        foreach (var path in paths) TryAdd(path,false);
        Status.Text = "Выберите программу или добавьте её .exe-файл.";
    }
    private void TryAdd(string path,bool selected)
    {
        try
        {
            path = ApplicationScopePolicy.ValidatePath(path);
            var existing = _applications.FirstOrDefault(app => string.Equals(app.Path,path,StringComparison.OrdinalIgnoreCase));
            if (existing is not null) { if (selected) existing.Selected = true; return; }
            _applications.Add(new ScopeApplication(path,selected));
        }
        catch { }
    }
    private void OnSearch(object sender,TextChangedEventArgs e)
    { if (Applications?.ItemsSource is not null) CollectionViewSource.GetDefaultView(_applications).Refresh(); }
    private void OnApplicationClick(object sender,RoutedEventArgs e) => SelectedRadio.IsChecked = true;
    private void OnAddFile(object sender,RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter="Программы (*.exe)|*.exe",CheckFileExists=true,Multiselect=true };
        if (picker.ShowDialog(this) != true) return;
        foreach (var file in picker.FileNames) TryAdd(file,true);
        SelectedRadio.IsChecked = true;
    }
    private void OnApply(object sender,RoutedEventArgs e)
    {
        try
        {
            var snapshot = ApplicationScopePolicy.Normalize(SelectedRadio.IsChecked == true,_applications.Where(app => app.Selected).Select(app => app.Path));
            ScopeEnabled = snapshot.Enabled; SelectedPaths = snapshot.Paths; DialogResult = true;
        }
        catch (Exception ex) { Error.Text = ex.Message; }
    }
    private void OnCancel(object sender,RoutedEventArgs e) => DialogResult = false;
}
internal sealed class ScopeApplication(string path,bool selected) : ObservableObject
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    private bool _selected = selected;
    public bool Selected { get => _selected;set => Set(ref _selected,value); }
}
