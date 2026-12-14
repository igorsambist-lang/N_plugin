using System;
using System.Windows;
using NPlugin.Core;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.UI.Infrastructure;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.Views.HeatLoss;

public partial class HeatLossWindow : NPluginWindow
{
    public HeatLossViewModel VM { get; }

    public HeatLossWindow()
    {
        VM = new HeatLossViewModel(ProfileStore.Load());
        VM.CloseWindow = Close;
        DataContext = VM;
        InitializeComponent();
        Loaded += (s, e) => VM.ActivateCurrentTab();
        Closed += OnClosedSaveProfile;
    }

    private static void OnClosedSaveProfile(object sender, EventArgs e)
    {
        try
        {
            ProfileStore.Save(((HeatLossWindow)sender).VM.Profile);
        }
        catch (Exception ex)
        {
            Log.Warn(Loc.Get("Heat_CannotSaveProfile") + ex.Message);
        }
    }
}
