using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using EZCode.Host.Services;
using EZCode.Plugins.Abstractions;
using Microsoft.Extensions.Logging;

namespace EZCode.Host.ViewModels;

public class MainWindowViewModel : INotifyPropertyChanged
{
    private readonly ILogger<MainWindowViewModel> _logger;
    private readonly IExtensionManager _extensionManager;

    private string _statusText = "Ready";
    private string _title = "EZCode IDE";

    public string StatusText
    {
        get => _statusText;
        set { _statusText = value; OnPropertyChanged(); }
    }

    public string Title
    {
        get => _title;
        set { _title = value; OnPropertyChanged(); }
    }

    public ObservableCollection<SidebarItemViewModel> SidebarItems { get; } = new();

    public MainWindowViewModel(ILogger<MainWindowViewModel> logger, IExtensionManager extensionManager)
    {
        _logger = logger;
        _extensionManager = extensionManager;

        // 监听扩展加载事件
        _extensionManager.ExtensionLoaded += (_, args) => RefreshSidebar();
        _extensionManager.ExtensionUnloaded += (_, args) => RefreshSidebar();

        RefreshSidebar();
        UpdateStatus();
    }

    private void RefreshSidebar()
    {
        SidebarItems.Clear();
        foreach (var ext in _extensionManager.LoadedExtensions)
        {
            var components = ext.GetUiComponents();
            if (components == null) continue;

            foreach (var component in components)
            {
                SidebarItems.Add(new SidebarItemViewModel
                {
                    Id = component.Id,
                    Label = component.Properties.TryGetValue("label", out var label) ? label?.ToString() ?? component.Id : component.Id,
                    Type = component.Type
                });
            }
            _logger.LogDebug("UI: Loaded {Count} UI components from {ExtId}", 
                components.Count(), ext.Manifest.Id);
        }
    }

    public void UpdateStatus()
    {
        var extCount = _extensionManager.LoadedExtensions.Count();
        StatusText = $"Extensions: {extCount} | Ready";
        Title = $"EZCode IDE v{System.Reflection.Assembly.GetExecutingAssembly().GetName().Version}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

public class SidebarItemViewModel
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Type { get; set; } = "";
}
