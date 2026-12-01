// Costas - a station-centric FT8/FT4 client.
// Copyright (C) 2026 Costas contributors
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. This program is distributed WITHOUT ANY WARRANTY;
// see the GNU General Public License in LICENSE for details.

using Avalonia.Controls;
using Ft8Client.App.ViewModels;
using Ft8Client.App.Services;

namespace Ft8Client.App.Views;

/// <summary>First-run setup.</summary>
public partial class SetupWindow : Window
{
    /// <summary>Creates the window.</summary>
    public SetupWindow()
    {
        InitializeComponent();
        WindowZoom.Attach(this);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SetupViewModel vm) vm.Close += Close;
        };
        Closed += (_, _) => (DataContext as SetupViewModel)?.Closed();
    }
}
