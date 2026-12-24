using ArqamBase.App.Core;
using Krypton.Toolkit;

namespace ArqamBase.App.Controls;

/// <summary>Buttons for the bar above a grid, all with the same space between them.</summary>
public static class Bar
{
    /// <summary>The space between the controls of a bar.</summary>
    public const int Gap = 8;

    /// <summary>A button sized to its text here: with AutoSize it grows after the bar is laid out and covers the next one.</summary>
    public static KryptonButton Button(string text) => new()
    {
        Text = text, Margin = new Padding(0, 3, Gap, 3), Size = SizeFor(text),
    };

    /// <summary>A size that fits the text; <paramref name="text"/> can be the longest the button will show.</summary>
    public static Size SizeFor(string text) => new(Math.Max(80, TextRenderer.MeasureText(text, Theme.BaseFont).Width + 24), Theme.RowHeight);

    public static FlowLayoutPanel Panel(params Control[] controls)
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Theme.RowHeight + 12, BackColor = Color.Transparent, WrapContents = false };
        bar.Controls.AddRange(controls);
        return bar;
    }

    public static KryptonTextBox Search(string hint, int width = 240) => new() { Width = width, Margin = new Padding(0, 4, Gap, 3), CueHint = { CueHintText = hint } };

    public static ComboBox Combo(int width) => new() { Width = width, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 4, Gap, 3) };
}
