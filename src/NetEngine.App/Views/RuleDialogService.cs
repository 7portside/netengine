using System;
using System.Collections.Generic;
using System.Windows;
using NetEngine.App.ViewModels;
using NetEngine.Core.Models;
using NetEngine.Core.Routing;

namespace NetEngine.App.Views;

/// <summary>Opens the rule editor and saves the result through the view model.</summary>
public static class RuleDialogService
{
    public static AppRule? CreateEmpty(Window owner, MainViewModel vm)
    {
        var preferred = PresetFactory.PickPreferredAdapter(vm.CurrentAdapters);
        var draft = new AppRule
        {
            TargetKind = preferred is not null ? RouteTargetKind.Adapter : RouteTargetKind.System,
            AdapterId = preferred?.Id ?? string.Empty,
            AdapterNameHint = preferred?.Name ?? string.Empty,
            Fallback = preferred is not null ? FallbackMode.System : FallbackMode.Block,
            FailClosed = vm.Settings.DefaultFailClosed,
            AutoAttach = true,
        };
        return ShowEditor(owner, vm, draft, isNew: true);
    }

    public static AppRule? CreatePreset(Window owner, MainViewModel vm, RulePreset preset)
    {
        var draft = vm.CreatePreset(preset);
        return ShowEditor(owner, vm, draft, isNew: true);
    }

    public static AppRule? Edit(Window owner, MainViewModel vm, AppRule rule)
    {
        return ShowEditor(owner, vm, rule.Clone(), isNew: false);
    }

    private static AppRule? ShowEditor(Window owner, MainViewModel vm, AppRule draft, bool isNew)
    {
        IReadOnlyList<AdapterInfo> adapters = vm.CurrentAdapters;
        var dialog = new RuleEditorWindow(draft, isNew, adapters, vm.Settings)
        {
            Owner = owner,
        };

        if (dialog.ShowDialog() == true && dialog.ResultRule is not null)
        {
            try
            {
                vm.SaveRule(dialog.ResultRule, isNew);
                return dialog.ResultRule;
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, "Не удалось сохранить правило:\n" + ex.Message, "NetEngine", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        return null;
    }
}
