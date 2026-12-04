using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using EmptyKeys.UserInterface;
using EmptyKeys.UserInterface.Controls;
using EmptyKeys.UserInterface.Data;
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
/// The store's "Browse ships" button (FAC-557): bottom left of SE's Buy tab, in the row that holds
/// Amount, Buy and Refresh, it opens <see cref="StoreShipsScreen"/>. That column holds only SE's own
/// Preview button, which the store view keeps collapsed. The row is found by the Buy button's
/// binding to <c>BuyCommand</c>, not by SE's generated element names.
///
/// <para>The button shows only when the server grants the Ships feature to this client. Every patch
/// here fails open: anything thrown, or a row not found, leaves the store screen as SE built it.</para>
///
/// <para><b>Grid offers leave SE's Buy list while the button shows</b>: ships are bought from the
/// Ships window only. Only <c>OfferedItems</c>, the Buy list, is filtered; the owner's Administration
/// list, built in the same pass, keeps every row. When the button stops showing (the feature
/// withdrawn, or a fault here) the store's items are asked for again, so the Buy list is rebuilt by
/// SE with the grid offers in it.</para>
/// </summary>
internal static class StoreShipsButtonPatch
{
    private const int MaxDepth = 40;

    private const string ButtonTip = "See every ship this store sells, turn it in 3D, read its bill, and buy it.";

    private static Button _button;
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
    /// must be rebuilt if the button stops showing.</summary>
    private static bool _filtered;

    private static readonly MethodInfo RefreshStoreItemsMethod =
        AccessTools.Method(typeof(MyStoreBlockViewModel), "RefreshStoreItems");

    [HarmonyPatch(typeof(MyGuiScreenStoreBlock), "CreateView")]
    internal static class CreateView
    {
        private static void Postfix(UIRoot __result)
        {
            _button = null;
            _shown = false;
            _filtered = false;
            if (__result == null || _disabled) return;
            try
            {
                Grid row = FindBuyRow(__result);
                if (row == null)
                {
                    Plugin.Log("store ships button not added: the Buy tab's button row was not found");
                    return;
                }
                _button = BuildButton();
                Grid.SetColumn(_button, 0);
                row.Children.Add(_button);
            }
            catch (Exception ex)
            {
                _button = null;
                _disabled = true;
                Plugin.Log("store ships button not added, store screen left as vanilla built it: " + ex);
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
                Plugin.Log("store ships button disabled for this session: " + ex);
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
            _button = null;
            _shown = false;
            _filtered = false;
        }
    }

    /// <summary>SE's answer to a store-items request, for the open screen: the Buy list it has just
    /// built loses its grid offers when the Browse ships button can show.</summary>
    [HarmonyPatch(typeof(MyStoreBlockViewModel), "OnGetStoreItems")]
    internal static class OnGetStoreItems
    {
        private static void Postfix(MyStoreBlockViewModel __instance, MyStoreBlock ___m_storeBlock)
        {
            if (ReferenceEquals(__instance, _closed)) return;
            _filtered = false;
            if (_disabled || _button == null || ___m_storeBlock == null || !StoreShipsComponent.Available) return;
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
            Plugin.Log("store ships button disabled for this session, Buy list left to SE: " + ex);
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

    private static Button BuildButton()
    {
        return new Button
        {
            Name = "FactionsStoreShips",
            Content = "Browse ships",
            Width = 200f,
            Margin = new Thickness(0f, 10f, 10f, 10f),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            ToolTip = new ToolTip { Content = ButtonTip },
            Command = new RelayCommand(OnOpenClicked),
        };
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
        if (_button != null) _button.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        // The button and the Buy list's grid offers trade places: one or the other, never neither.
        if (visible)
        {
            if (!_filtered && !_disabled && _button != null) HideGridOffers(_viewModel);
        }
        else
        {
            RestoreGridOffers(_viewModel);
        }
    }

    /// <summary>The grid holding the Buy tab's Buy button: the row with Amount, Buy and Refresh.</summary>
    private static Grid FindBuyRow(UIElement root)
    {
        var queue = new Queue<(UIElement Element, Grid Parent, int Depth)>();
        queue.Enqueue((root, null, 0));
        var children = new List<UIElement>();
        while (queue.Count > 0)
        {
            var entry = queue.Dequeue();
            if (entry.Depth > MaxDepth) continue;
            if (entry.Element is Button button && entry.Parent != null && HasPath(button, "BuyCommand"))
                return entry.Parent;
            children.Clear();
            AppendChildren(entry.Element, children);
            Grid asGrid = entry.Element as Grid;
            foreach (UIElement child in children)
                if (child != null) queue.Enqueue((child, asGrid ?? entry.Parent, entry.Depth + 1));
        }
        return null;
    }

    /// <summary>Whether one of the element's bindings names <paramref name="path"/>. Read from
    /// <c>Binding.PropertyName</c>, which the constructor sets: <c>Binding.Path</c> is built only once
    /// a source is attached, and in a <c>CreateView</c> postfix the view has no DataContext yet, so
    /// every binding's <c>Path</c> is still null there.</summary>
    private static bool HasPath(UIElement element, string path)
    {
        List<BindingExpression> bindings = BindingOperations.GetAllBindings(element);
        if (bindings == null) return false;
        foreach (BindingExpression b in bindings)
        {
            Binding parent = b?.ParentBinding;
            if (parent != null && string.Equals(parent.PropertyName, path, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>Every way the generated view holds a child (see ShipAssetButtons).</summary>
    private static void AppendChildren(UIElement element, List<UIElement> into)
    {
        if (element is Panel panel && panel.Children != null)
            foreach (UIElement child in panel.Children) into.Add(child);
        if (element is ItemsControl items)
        {
            if (items.ItemsSource != null)
                foreach (object item in items.ItemsSource)
                    if (item is UIElement child) into.Add(child);
            if (items.Items != null)
                foreach (object item in items.Items)
                    if (item is UIElement child) into.Add(child);
        }
        if (element is ContentControl content && content.Content is UIElement inner) into.Add(inner);
        if (element is Border border && border.Child != null) into.Add(border.Child);
    }
}
