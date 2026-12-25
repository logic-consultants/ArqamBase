using System.Text.RegularExpressions;

namespace ArqamBase.App.Controls;

/// <summary>A list of message fields, such as {Student Name}. Choosing one writes it in the message where the cursor is.</summary>
public sealed partial class FieldPicker : ComboBox
{
    private const string Hint = "Add a field…";
    private readonly TextBoxBase _target;
    private string _shown = "";

    [GeneratedRegex(@"\{[^{}]+\}")]
    private static partial Regex Fields();

    public FieldPicker(TextBoxBase target)
    {
        _target = target;
        DropDownStyle = ComboBoxStyle.DropDownList;
        MaxDropDownItems = 20;
        Width = 170;
    }

    /// <summary>The fields to choose from, written as "{Father} {Student Name}".</summary>
    public void Show(string fields)
    {
        if (fields == _shown) return;
        _shown = fields;
        Items.Clear();
        Items.Add(Hint);
        foreach (Match m in Fields().Matches(fields)) Items.Add(m.Value);
        SelectedIndex = 0;
    }

    protected override void OnSelectionChangeCommitted(EventArgs e)
    {
        base.OnSelectionChangeCommitted(e);
        if (SelectedIndex <= 0) return;
        var field = (string)SelectedItem!;
        SelectedIndex = 0;
        // Added after anything selected, never in its place; and nothing is left selected, or the next key would wipe the message.
        var at = _target.SelectionStart + _target.SelectionLength;
        _target.Select(at, 0);
        _target.SelectedText = field;
        _target.Focus();
        _target.Select(at + field.Length, 0);
    }
}
