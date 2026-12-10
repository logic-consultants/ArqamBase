using System.Runtime.CompilerServices;
using Krypton.Toolkit;

namespace ArqamBase.App.Controls;

/// <summary>
/// The same behaviour on every date field: a single click pops up a calendar to pick a date, a double click puts in today.
/// Date pickers are found automatically under a screen or form (<see cref="AttachAll"/>); date text boxes are attached by
/// <see cref="FieldPanel.DateText"/> or by the screen; editable date cells of an <see cref="AccessGrid"/> do it themselves.
/// Read-only and disabled fields are left alone.
/// </summary>
public static class DateAssist
{
    private static readonly ConditionalWeakTable<Control, object> Attached = new();

    /// <summary>Attaches every date picker under <paramref name="root"/>, including pickers added later.</summary>
    public static void AttachAll(Control root)
    {
        if (Attached.TryGetValue(root, out _)) return;
        Attached.Add(root, new object());
        switch (root)
        {
            case KryptonDateTimePicker k: Attach(k); return;
            case DateTimePicker d: Attach(d); return;
        }
        foreach (Control child in root.Controls) AttachAll(child);
        root.ControlAdded += (_, e) => { if (e.Control is not null) AttachAll(e.Control); };
    }

    /// <summary>A dd/MM/yyyy text box. <paramref name="picked"/> runs after a date is put in (e.g. to update what depends on it).</summary>
    public static void Attach(KryptonTextBox box, Action? picked = null)
    {
        void Put(DateTime d)
        {
            box.Text = d.ToString("dd/MM/yyyy");
            box.DataBindings[nameof(box.Text)]?.WriteValue();
            picked?.Invoke();
        }
        Clicks(box.TextBox,
            ok: () => !box.ReadOnly && box.Enabled,
            single: () => Show(box, box.RectangleToScreen(box.ClientRectangle), ColumnFilter.ParseDate(box.Text), Put),
            twice: () => Put(DateTime.Today));
    }

    public static void Attach(KryptonDateTimePicker picker)
    {
        void Put(DateTime d)
        {
            if (picker.ShowCheckBox) picker.Checked = true;
            picker.Value = d.Date < picker.MinDate ? picker.MinDate : d.Date > picker.MaxDate ? picker.MaxDate : d.Date;
        }
        // The picker's own drop-down button (right) and tick box (left) keep working as before.
        Clicks(picker,
            ok: () => picker.Enabled,
            single: () => Show(picker, picker.RectangleToScreen(picker.ClientRectangle), picker.Checked || !picker.ShowCheckBox ? picker.Value : null, Put),
            twice: () => Put(DateTime.Today),
            where: p => p.X < picker.Width - 24 && (!picker.ShowCheckBox || p.X > 22));
    }

    public static void Attach(DateTimePicker picker)
    {
        void Put(DateTime d)
        {
            if (picker.ShowCheckBox) picker.Checked = true;
            picker.Value = d.Date < picker.MinDate ? picker.MinDate : d.Date > picker.MaxDate ? picker.MaxDate : d.Date;
        }
        Clicks(picker,
            ok: () => picker.Enabled,
            single: () => Show(picker, picker.RectangleToScreen(picker.ClientRectangle), picker.Checked || !picker.ShowCheckBox ? picker.Value : null, Put),
            twice: () => Put(DateTime.Today),
            where: p => p.X < picker.Width - 24 && (!picker.ShowCheckBox || p.X > 22));
    }

    /// <summary>
    /// Tells a single click from a double click: the single-click action waits for the double-click time, and a second click cancels it.
    /// </summary>
    internal static void Clicks(Control control, Func<bool> ok, Action single, Action twice, Func<Point, bool>? where = null)
    {
        var timer = new System.Windows.Forms.Timer { Interval = SystemInformation.DoubleClickTime };
        var skipUp = false;
        timer.Tick += (_, _) => { timer.Stop(); if (!control.IsDisposed && ok()) single(); };
        control.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || e.Clicks < 2) return;
            timer.Stop();
            skipUp = true;
            if (ok() && (where?.Invoke(e.Location) ?? true)) twice();
        };
        control.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            if (skipUp) { skipUp = false; return; }
            if (where?.Invoke(e.Location) ?? true) timer.Start();
        };
        control.KeyDown += (_, _) => timer.Stop(); // typing straight away: no calendar
        control.Disposed += (_, _) => timer.Dispose();
    }

    /// <summary>Replaces the calendar pop-up (off-screen tests use it so nothing appears on the desktop).</summary>
    internal static Action<Control, Rectangle, DateTime?, Action<DateTime>>? PopupOverride { get; set; }

    /// <summary>Pops up a month calendar under <paramref name="below"/> (screen coordinates); clicking a day calls <paramref name="pick"/>.</summary>
    public static void Show(Control owner, Rectangle below, DateTime? current, Action<DateTime> pick)
    {
        if (PopupOverride is { } test) { test(owner, below, current, pick); return; }
        var calendar = new MonthCalendar { MaxSelectionCount = 1, ShowToday = true, ShowTodayCircle = true, Margin = Padding.Empty };
        if (current is { } c && c >= calendar.MinDate && c <= calendar.MaxDate) calendar.SetDate(c);
        var host = new ToolStripControlHost(calendar) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = calendar.Size };
        var drop = new ToolStripDropDown { Padding = Padding.Empty, AutoClose = true };
        drop.Items.Add(host);
        drop.Closed += (_, _) => owner.BeginInvoke(() => drop.Dispose());
        calendar.DateSelected += (_, e) =>
        {
            drop.Close();
            pick(e.Start.Date);
        };
        calendar.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { drop.Close(); pick(calendar.SelectionStart.Date); }
            else if (e.KeyCode == Keys.Escape) drop.Close();
        };
        // Below the field, or above it when there is no room on the screen.
        var screen = Screen.FromRectangle(below).WorkingArea;
        var size = drop.GetPreferredSize(Size.Empty);
        var x = Math.Max(screen.Left, Math.Min(below.Left, screen.Right - size.Width));
        var y = below.Bottom + size.Height <= screen.Bottom ? below.Bottom : below.Top - size.Height;
        drop.Show(new Point(x, y));
        calendar.Focus();
    }
}
