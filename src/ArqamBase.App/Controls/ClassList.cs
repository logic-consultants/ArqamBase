using ArqamBase.App.Core;

namespace ArqamBase.App.Controls;

/// <summary>The classes under their departments, each with its number of students on roll (Class information, Promotion).</summary>
public sealed class ClassList : ListBox
{
    private bool _filling;

    /// <summary>The user picked a class.</summary>
    public event Action<ClassInfo>? ClassPicked;

    public ClassList()
    {
        Dock = DockStyle.Fill;
        BorderStyle = BorderStyle.None;
        DrawMode = DrawMode.OwnerDrawFixed;
        IntegralHeight = false;
        ItemHeight = Theme.RowHeight;
        BackColor = Theme.CardBack;
        Theme.Changed += ThemeChanged;
    }

    public ClassInfo? Current => SelectedItem as ClassInfo;

    /// <summary>Shows the classes and keeps the chosen one, without raising <see cref="ClassPicked"/>.</summary>
    public void Set(IEnumerable<ClassInfo> classes, int? select)
    {
        _filling = true;
        BeginUpdate();
        Items.Clear();
        foreach (var department in classes.GroupBy(c => c.Department))
        {
            Items.Add(department.Key); // a caption
            foreach (var c in department) Items.Add(c);
        }
        SelectedItem = Items.OfType<ClassInfo>().FirstOrDefault(c => c.Id == select);
        EndUpdate();
        _filling = false;
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        if (_filling) return;
        if (Current is { } c) ClassPicked?.Invoke(c);
        else if (SelectedIndex >= 0 && SelectedIndex + 1 < Items.Count) SelectedIndex++; // captions are skipped
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count) return;
        var item = Items[e.Index];
        using (var back = new SolidBrush(item is ClassInfo && (e.State & DrawItemState.Selected) != 0 ? Theme.Selected : Theme.CardBack))
            e.Graphics.FillRectangle(back, e.Bounds);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        if (item is ClassInfo c)
        {
            var box = new Rectangle(e.Bounds.X + 16, e.Bounds.Y, e.Bounds.Width - 24, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, c.Name, Theme.BaseFont, new Rectangle(box.X, box.Y, box.Width - 40, box.Height), Theme.Text, flags);
            TextRenderer.DrawText(e.Graphics, $"{c.Strength:N0}", Theme.BaseFont, box, Theme.Muted, flags | TextFormatFlags.Right);
        }
        else
            TextRenderer.DrawText(e.Graphics, $"{item}".ToUpperInvariant(), Theme.BaseFont, Rectangle.Inflate(e.Bounds, -6, 0), Theme.Muted, flags);
    }

    private void ThemeChanged(object? sender, EventArgs e) { BackColor = Theme.CardBack; Invalidate(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Theme.Changed -= ThemeChanged;
        base.Dispose(disposing);
    }
}
