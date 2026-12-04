using System;
using System.Collections.Generic;
using EmptyKeys.UserInterface;
using EmptyKeys.UserInterface.Controls;
using EmptyKeys.UserInterface.Data;
using HarmonyLib;
using SpaceEngineers.Game.GUI;

namespace FactionsUI.Patches;

/// <summary>
/// Moves the store screen's "Next restock" timer out of the tab row. SE draws it inside each tab's
/// inventory column and lifts it 43 px into the band beside the tabs, which is empty while the store
/// has its four vanilla tabs. The Withdraw goods, Deposit goods and Ships tabs reach that band, and the
/// timer was drawn over them (FAC-557, seen in game 2026-12-04). It now sits right-aligned on the
/// "Select Inventory:" line, which leaves the whole row to the tabs.
///
/// <para>The timer is found by its binding to <c>NextUpdateTimer</c> and a negative top margin, not by
/// SE's generated element names. Fails open: anything not found, or thrown, leaves the view as SE
/// built it.</para>
/// </summary>
internal static class StoreRestockTimerPatch
{
    private const int MaxDepth = 40;

    /// <summary>Set on the first fault, so a view SE has changed costs one log line, not one per open.</summary>
    private static bool _disabled;

    [HarmonyPatch(typeof(MyGuiScreenStoreBlock), "CreateView")]
    internal static class CreateView
    {
        private static void Postfix(UIRoot __result)
        {
            if (__result == null || _disabled) return;
            try
            {
                foreach (TextBlock timer in FindLiftedTimers(__result))
                {
                    timer.Margin = new Thickness(0f, 0f, 0f, 5f);
                    timer.HorizontalAlignment = HorizontalAlignment.Right;
                }
            }
            catch (Exception ex)
            {
                _disabled = true;
                Plugin.Log("store restock timer left where SE draws it: " + ex);
            }
        }
    }

    private static List<TextBlock> FindLiftedTimers(UIElement root)
    {
        var found = new List<TextBlock>();
        var queue = new Queue<(UIElement Element, int Depth)>();
        queue.Enqueue((root, 0));
        var children = new List<UIElement>();
        while (queue.Count > 0)
        {
            var entry = queue.Dequeue();
            if (entry.Depth > MaxDepth) continue;
            if (entry.Element is TextBlock text && text.Margin.Top < 0f && HasPath(text, "NextUpdateTimer"))
                found.Add(text);
            children.Clear();
            AppendChildren(entry.Element, children);
            foreach (UIElement child in children)
                if (child != null) queue.Enqueue((child, entry.Depth + 1));
        }
        return found;
    }

    /// <summary>Read from <c>Binding.PropertyName</c>: <c>Binding.Path</c> stays null until the view
    /// has a DataContext, which it does not have yet in a <c>CreateView</c> postfix.</summary>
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
