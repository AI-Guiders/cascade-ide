using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Editor;

namespace Passenger.App.Docking;

/// <summary>One row in the CascadeChord HUD overlay dropdown (ported from CascadeIDE).</summary>
internal sealed record CascadeChordOverlaySuggestion(
    string Alias,
    string CommandId,
    Words Title,
    string ProfileTag,
    bool RequiresEnter);

/// <summary>Centered melody mirror control (ported from CascadeIDE <c>CascadeChordHudStripView</c>
/// <c>ChordMirrorHost</c>): non-focusable so editor keeps focus while typing melody glyphs.</summary>
public sealed class CascadeChordMirrorView : Border
{
    private readonly TextBlock text = new()
    {
        Classes = { StyleClasses.Code },
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private readonly TextBlock profileText = new()
    {
        Classes = { StyleClasses.Caption, StyleClasses.Muted },
        VerticalAlignment = VerticalAlignment.Center,
    };

    public CascadeChordMirrorView()
    {
        Focusable = false;
        MinWidth = 180;
        MaxWidth = PopupFrame.Narrow;
        Padding = new Thickness(Gaps.Normal, Gaps.Tight);
        BorderThickness = Hairlines.Round;
        VerticalAlignment = VerticalAlignment.Center;

        this.Bind(BackgroundProperty, this.GetResourceObservable(TokenKeys.TitleBar_Hover));
        this.Bind(BorderBrushProperty, this.GetResourceObservable(TokenKeys.TitleBar_Rule));
        this.Bind(CornerRadiusProperty, this.GetResourceObservable(TokenKeys.ControlRadius));
        text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable(TokenKeys.TitleBar_Text));
        profileText.Bind(TextBlock.ForegroundProperty, profileText.GetResourceObservable(TokenKeys.TitleBar_Text));

        ShrinkingRow.SetKeepsWidth(profileText, true);
        Child = new ShrinkingRow
        {
            Spacing = Gaps.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { text, profileText },
        };
    }

    internal void Update(bool isArmed, KeyGesture rootGesture, string melodyTail, string activeProfileTag)
    {
        Words rootWords = KeyWords.Of(rootGesture.Key, rootGesture.KeyModifiers);
        if (!isArmed)
        {
            text.Classes.Remove(StyleClasses.Strong);
            ShownWords.Set(text, TextBlock.TextProperty, rootWords);
            profileText.IsVisible = false;
            return;
        }

        text.Classes.Add(StyleClasses.Strong);
        Words mirrorWords = string.IsNullOrEmpty(melodyTail)
            ? Words.Joined("  ", rootWords, Words.Code("c:…"))
            : Words.Joined("  ", rootWords, Words.Code(melodyTail));
        ShownWords.Set(text, TextBlock.TextProperty, mirrorWords);
        profileText.IsVisible = true;
        ShownWords.Set(profileText, TextBlock.TextProperty, Words.Code(activeProfileTag));
    }
}

/// <summary>Centered CascadeChord suggestions dropdown below the top <see cref="CommandArmedStripLampCell"/> +
/// <see cref="CascadeChordMirrorView"/> (ported from CascadeIDE <c>ChordSuggestionsPopup</c>).</summary>
public sealed class CascadeChordOverlayView : Border
{
    private readonly TextBlock footerText = new()
    {
        Classes = { StyleClasses.Caption, StyleClasses.Muted },
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly ToolWindows.EmptyState emptyText = new(Navigation.NavigationWords.NoActionsMatch)
    {
        IsVisible = false,
    };

    private readonly ListBox list = new()
    {
        MaxHeight = 280,
        Focusable = false,
        Background = Brushes.Transparent,
    };

    private Action<string>? pickSuggestion;

    public CascadeChordOverlayView()
    {
        Focusable = false;
        IsVisible = false;
        Width = PopupFrame.Medium;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(0, Gaps.Screen + Gaps.Normal, 0, 0);
        Padding = PopupFrame.CardInset;
        BorderThickness = Hairlines.Round;
        Classes.Add(StyleClasses.Popup);

        this.Bind(BackgroundProperty, this.GetResourceObservable(TokenKeys.Popup));
        this.Bind(BorderBrushProperty, this.GetResourceObservable(TokenKeys.PopupBorder));
        this.Bind(CornerRadiusProperty, this.GetResourceObservable(TokenKeys.PopupRadius));
        this.Bind(BoxShadowProperty, this.GetResourceObservable(TokenKeys.PopupShadow));

        ReusedRows.Use(list, SuggestionRow);
        list.SelectionChanged += (_, e) =>
        {
            if (e.AddedItems.Count > 0 && e.AddedItems[0] is CascadeChordOverlaySuggestion item)
            {
                list.SelectedItem = null;
                pickSuggestion?.Invoke(item.Alias);
            }
        };

        Child = new StackPanel
        {
            Spacing = Gaps.Small,
            Children = { emptyText, list, footerText },
        };
    }

    internal void Bind(Action<string> pick) => pickSuggestion = pick;

    internal void Update(
        bool isArmed,
        KeyGesture paletteGesture,
        string melodyTail,
        IReadOnlyList<CascadeChordOverlaySuggestion> suggestions)
    {
        bool open = isArmed && !string.IsNullOrEmpty(melodyTail);
        IsVisible = open;
        if (!open)
        {
            list.ItemsSource = null;
            return;
        }

        Words footerWords = Words.Joined(
            " · ",
            KeyWords.Of(Avalonia.Input.Key.Escape),
            Words.Code("/"),
            KeyWords.Of(paletteGesture.Key, paletteGesture.KeyModifiers));
        ShownWords.Set(footerText, TextBlock.TextProperty, footerWords);

        bool hasRows = suggestions.Count > 0;
        emptyText.IsVisible = !hasRows;
        list.IsVisible = hasRows;
        list.ItemsSource = suggestions;
    }

    private static Control SuggestionRow()
    {
        TextBlock alias = new()
        {
            Classes = { StyleClasses.Code, StyleClasses.Strong },
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, Gaps.Normal, 0),
        };
        TextBlock title = new()
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        TextBlock hint = ListRow.DetailText();
        ShrinkingRow.SetKeepsWidth(alias, true);
        ShrinkingRow.SetKeepsWidth(hint, true);
        ShrinkingRow row = new()
        {
            Height = ListRow.Height,
            Margin = ListRow.Inset,
            Background = Brushes.Transparent,
            Children = { alias, title, hint },
        };
        return row.Showing<CascadeChordOverlaySuggestion>(item =>
        {
            ShownWords.Set(alias, TextBlock.TextProperty, Words.Code(item.Alias));
            ShownWords.Set(title, TextBlock.TextProperty, item.Title);
            string badge = item.RequiresEnter ? $"{item.ProfileTag} · ↵" : item.ProfileTag;
            ShownWords.Set(hint, TextBlock.TextProperty, Words.Code(badge));
        });
    }
}
