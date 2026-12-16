using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.CryptoQrStudio.UI;

namespace Toolbox.Extension.CryptoQrStudio;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #21: Crypto, Keys &amp; QR Studio.
/// </summary>
public sealed class CryptoQrExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.crypto-qr-studio";
    public const string ActivityId = "toolbox.crypto-qr-studio.activity";
    public const string StatusBarItemId = "toolbox.crypto-qr-studio.status";

    public const string CmdOpenQr = "cryptoQr.openQr";
    public const string CmdOpenKeys = "cryptoQr.openKeys";
    public const string CmdOpenAesHmac = "cryptoQr.openAesHmac";

    private IExtensionContext? _context;
    private CryptoQrTabView? _activeTab;
    private string? _activeTabId;
    private int _tabCounter;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Crypto & QR",
            IconGlyph = "\uE8D7",
            Order = 210,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenQr
        });

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenQr,
                Title = "Open QR Code Studio",
                Category = "Crypto & QR",
                IconGlyph = "\uED14",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchActiveTab(CryptoQrMode.QrStudio);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenKeys,
                Title = "Open RSA / ECDSA Keys & CSR",
                Category = "Crypto & QR",
                IconGlyph = "\uE8D7",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchActiveTab(CryptoQrMode.KeysAndCerts);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenAesHmac,
                Title = "Open AES-256-GCM & HMAC",
                Category = "Crypto & QR",
                IconGlyph = "\uE72E",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchActiveTab(CryptoQrMode.AesAndHmac);
                return Task.CompletedTask;
            }));

        UpdateStatusBar("Crypto & QR: Ready");
        context.Logger.Info("CryptoQrStudio", "Activated Crypto, Keys & QR Studio extension.");
    }

    public void Deactivate()
    {
        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.Logger.Info("CryptoQrStudio", "Deactivated Crypto, Keys & QR Studio extension.");
        }

        _activeTab = null;
        _activeTabId = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        return new CryptoQrSidebarView(
            onOpenMode: OpenOrSwitchActiveTab,
            onQrPreset: OpenQrPreset);
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = new CryptoQrTabView(_context, UpdateStatusBar);
        _activeTab = view;
        return view;
    }

    private void OpenWorkspaceTab(CryptoQrMode mode)
    {
        if (_context is null) return;

        _tabCounter++;
        string tabId = $"cryptoQr.tab.{_tabCounter}";
        string title = _tabCounter == 1 ? "Crypto & QR Studio" : $"Crypto & QR {_tabCounter}";

        var view = new CryptoQrTabView(_context, UpdateStatusBar);
        view.SwitchMode(mode);
        _activeTab = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = title,
            Tooltip = "Crypto, Keys & QR Studio",
            IconGlyph = "\uE8D7",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });
    }

    private void OpenOrSwitchActiveTab(CryptoQrMode mode)
    {
        if (_context is null) return;

        if (_activeTab is not null && !string.IsNullOrEmpty(_activeTabId))
        {
            IReadOnlyList<string> openTabs = _context.Workbench.GetOpenTabIds();
            if (openTabs.Contains(_activeTabId, StringComparer.Ordinal))
            {
                _context.Workbench.FocusTab(_activeTabId);
                _activeTab.SwitchMode(mode);
                return;
            }
        }

        OpenWorkspaceTab(mode);
    }

    private void OpenQrPreset(QrPresetKind kind)
    {
        OpenOrSwitchActiveTab(CryptoQrMode.QrStudio);
        _activeTab?.ApplyQrPreset(kind);
    }

    private void UpdateStatusBar(string text)
    {
        if (_context is null) return;

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = text,
            Tooltip = "Crypto, Keys & QR Studio",
            Alignment = StatusBarAlignment.Right,
            Priority = 210,
            CommandId = CmdOpenQr,
            ExtensionId = ExtensionId
        });
    }

    private Task RunOnUiThreadAsync(Func<Task> action)
    {
        if (_context is null) return Task.CompletedTask;

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Workbench.DispatchOnUIThread(async () =>
        {
            try
            {
                await action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }
}
