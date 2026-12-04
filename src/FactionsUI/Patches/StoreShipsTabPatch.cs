using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using EmptyKeys.UserInterface;
using EmptyKeys.UserInterface.Controls;
using EmptyKeys.UserInterface.Input;
using FactionsUI.Ships;
using FactionsUI.Store;
using HarmonyLib;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Screens.Models;
using Sandbox.Game.Screens.ViewModels;
using SpaceEngineers.Game.GUI;
using VRage.Game.ObjectBuilders.Definitions;

namespace FactionsUI.Patches;

/// <summary>
/// The store block's Ships tab (FAC-557): one button that opens <see cref="StoreShipsScreen"/>,
/// for the reason <see cref="StoreNodeTransferPatch"/> gives. The store screen's tabs are generated
/// from XAML, and nothing of ours can be bound through them, so the tab is a launcher.
///
/// <para>The tab shows only when the server grants the Ships feature to this client. Every patch
/// here fails open: anything thrown leaves the store screen exactly as SE built it.</para>
///
/// <para><b>Grid offers leave SE's Buy tab while the Ships tab shows</b> (slice 4): ships are
/// bought from the Ships tab only. Only <c>OfferedItems</c>, the Buy list, is filtered; the owner's
/// Administration list, built in the same pass, keeps every row. When the Ships tab stops showing
/// (the feature withdrawn, or a fault here) the store's items are asked for again, so the Buy tab
/// is rebuilt by SE with the grid offers in it.</para>
/// </summary>
internal static class StoreShipsTabPatch
{
    private static TabItem _tab;
    private static bool _shown;
    private static MyStoreBlockViewModel _viewModel;
    private static MyStoreBlock _block;

    /// <summary>The view model whose screen has begun closing. SE keeps updating a screen while it
    /// fades out, so without this the <see cref="Update"/> postfix would adopt the dead screen
    /// again.</summary>
    private static object _closed;

    /// <summary>Set on the first fault: the update runs every frame.</summary>
    private static bool _disabled;

    /// <summary>Whether grid offers were taken out of the open screen's Buy list, and so whether it
    /// must be rebuilt if the Ships tab stops showing.</summary>
    private static bool _filtered;

    private static readonly MethodInfo RefreshStoreItemsMethod =
        AccessTools.Method(typeof(MyStoreBlockViewModel), "RefreshStoreItems");

    [HarmonyPatch(typeof(MyGuiScreenStoreBlock), "CreateView")]
    internal static class CreateView
    {
        private static void Postfix(UIRoot __result)
        {
            _tab = null;
            _shown = false;
            _filtered = false;
            if (__result == null || _disabled) return;
            try
            {
                TabControl tabs = FindTabControl(__result);
                var items = tabs != null ? tabs.ItemsSource as ObservableCollection<object> : null;
                if (items == null) return;
                _tab = BuildTab();
                items.Add(_tab);
            }
            catch (Exception ex)
            {
                _tab = null;
                _disabled = true;
                Plugin.Log("store ships tab not added, store screen left as vanilla built it: " + ex);
            }
        }
    }

    [HarmonyPatch(typeof(MyStoreBlockViewModel), "Update")]
    internal static class Update
    {
        private static void Postfix(MyStoreBlockViewModel __instance, MyStoreBlock ___m_storeBlock)
        {
            if (_disabled || ReferenceEquals(__instance, _closed)) return;
            try
            {
                _viewModel = __instance;
                _block = ___m_storeBlock;
                Show(_block != null && StoreShipsComponent.Available);
            }
            catch (Exception ex)
            {
                _disabled = true;
                Show(false);
                Plugin.Log("store ships tab disabled for this session: " + ex);
            }
        }
    }

    /// <summary>Bound to <c>MyViewModelBase</c>'s, as in <see cref="StoreNodeTransferPatch"/>, so it
    /// runs for every MVVM screen that closes; only a store screen ends the store's state.</summary>
    [HarmonyPatch(typeof(MyStoreBlockViewModel), "OnScreenClosing")]
    internal static class OnScreenClosing
    {
        private static void Postfix(object __instance)
        {
            if (!(__instance is MyStoreBlockViewModel)) return;
            _closed = __instance;
            _viewModel = null;
            _block = null;
            _tab = null;
            _shown = false;
            _filtered = false;
        }
    }

    /// <summary>SE's answer to a store-items request, for the open screen: the Buy list it has just
    /// built loses its grid offers when the Ships tab can show.</summary>
    [HarmonyPatch(typeof(MyStoreBlockViewModel), "OnGetStoreItems")]
    internal static class OnGetStoreItems
    {
        private static void Postfix(MyStoreBlockViewModel __instance, MyStoreBlock ___m_storeBlock)
        {
            if (ReferenceEquals(__instance, _closed)) return;
            _filtered = false;
            if (_disabled || _tab == null || ___m_storeBlock == null || !StoreShipsComponent.Available) return;
            HideGridOffers(__instance);
        }
    }

    private static void HideGridOffers(MyStoreBlockViewModel viewModel)
    {
        if (viewModel == null) return;
        // Set first: a fault part-way must still rebuild the list it may already have changed.
        _filtered = true;
        try
        {
            ObservableCollection<MyStoreItemModel> offers = viewModel.OfferedItems;
            if (offers != null && offers.Any(o => o != null && o.ItemType == ItemTypes.Grid))
            {
                viewModel.OfferedItems = new ObservableCollection<MyStoreItemModel>(
                    offers.Where(o => o == null || o.ItemType != ItemTypes.Grid));
                MyStoreItemModel selected = viewModel.SelectedOfferItem;
                if (selected != null && selected.ItemType == ItemTypes.Grid) viewModel.SelectedOfferItem = null;
            }
        }
        catch (Exception ex)
        {
            _disabled = true;
            Show(false);
            RestoreGridOffers(viewModel);
            Plugin.Log("store ships tab disabled for this session, Buy tab left to SE: " + ex);
        }
    }

    /// <summary>Asks the store for its items again, so SE rebuilds the Buy list unfiltered.</summary>
    private static void RestoreGridOffers(MyStoreBlockViewModel viewModel)
    {
        if (!_filtered) return;
        _filtered = false;
        try
        {
            if (viewModel != null && RefreshStoreItemsMethod != null) RefreshStoreItemsMethod.Invoke(viewModel, null);
        }
        catch (Exception ex)
        {
            Plugin.Log("store Buy tab could not be rebuilt with its grid offers: " + ex);
        }
    }

    private static TabItem BuildTab()
    {
        var tab = new TabItem
        {
            Name = "FactionsStoreShips",
            Header = "Ships",
            Visibility = Visibility.Collapsed,
        };

        var panel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(new TextBlock
        {
            Text = "See every ship this store sells, turn it in 3D, read its bill, and buy it.",
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0f, 0f, 0f, 16f),
        });
        panel.Children.Add(new Button
        {
            Width = 320f,
            Height = 44f,
            HorizontalAlignment = HorizontalAlignment.Center,
            Content = "Browse ships",
            Command = new RelayCommand(OnOpenClicked),
        });
        tab.Content = panel;
        return tab;
    }

    private static void OnOpenClicked(object parameter)
    {
        try
        {
            if (_block != null) StoreShipsScreen.Open(_block, _viewModel);
        }
        catch (Exception ex)
        {
            Plugin.Log("store ships window open failed: " + ex);
        }
    }

    private static void Show(bool visible)
    {
        if (_shown == visible) return;
        _shown = visible;
        if (_tab != null) _tab.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        // The tab and the Buy list's grid offers trade places: one or the other, never neither.
        if (visible)
        {
            if (!_filtered && !_disabled && _tab != null) HideGridOffers(_viewModel);
        }
        else
        {
            RestoreGridOffers(_viewModel);
        }
    }

    private static TabControl FindTabControl(UIRoot view)
    {
        foreach (FieldInfo field in AccessTools.GetDeclaredFields(view.GetType()))
        {
            if (!typeof(TabControl).IsAssignableFrom(field.FieldType)) continue;
            var tabs = field.GetValue(view) as TabControl;
            if (tabs != null) return tabs;
        }
        return null;
    }
}
