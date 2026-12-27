using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;

namespace MeloPix;

/// <summary>A list that can take a new order or content in one step, so the table is told once and not once per row.</summary>
public sealed class RowList<T> : ObservableCollection<T>
{
    public void Replace(IEnumerable<T> rows)
    {
        List<T> next = rows.ToList();
        if (next.SequenceEqual(Items)) return;
        Items.Clear();
        foreach (T row in next) Items.Add(row);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

public interface IFilterRow
{
    /// <summary>
    /// False while the filter hides the row. Only changing the filter changes this, so a row does not vanish under the
    /// user's hands when an edit stops it from matching.
    /// </summary>
    bool IsShown { get; set; }
}

/// <summary>One value in a column's list, with the number of songs that have it.</summary>
public sealed class FilterValue(string text, int count, bool isTicked, Action<FilterValue> ticked) : Observable
{
    private bool _isTicked = isTicked;
    public string Text { get; } = text;
    public string Label => Text == "" ? "(blank)" : Text;
    public int Count { get; } = count;
    public bool IsTicked { get => _isTicked; set { if (Set(ref _isTicked, value)) ticked(this); } }
}

/// <summary>The filter behind one column header: type a part of the text, or tick exact values.</summary>
public sealed class ColumnFilter : Observable
{
    private static readonly StringComparer Natural = StringComparer.Create(CultureInfo.GetCultureInfo("th-TH"), CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    private readonly HashSet<string> _ticked = [];
    private readonly Func<ColumnFilter, IEnumerable<string>> _values;
    private readonly Action _changed;
    private List<FilterValue> _all = [];
    private string _text = "";

    public ColumnFilter(string name, bool hasList, Func<ColumnFilter, IEnumerable<string>> values, Action changed)
    {
        (Name, HasList, _values, _changed) = (name, hasList, values, changed);
        ClearCommand = new Command(() => { Reset(); LoadValues(); _changed(); }, () => IsActive);
    }

    public string Name { get; }
    public bool HasList { get; }
    public string Heading => $"Filter by {Name.ToLowerInvariant()}";
    public string SearchHint => $"Search {Name.ToLowerInvariant()}";
    public string ButtonHint => IsActive ? $"{Heading}: {Summary}" : Heading;
    public ICommand ClearCommand { get; }

    public string Text
    {
        get => _text;
        set
        {
            if (!Set(ref _text, value ?? "")) return;
            Notify(nameof(Values));
            // Once values are ticked, typing only searches the list for more of them.
            if (_ticked.Count == 0) Changed();
        }
    }

    public IReadOnlyList<FilterValue> Values => _all.Where(v => Contains(v.Text)).ToList();
    public bool IsActive => _ticked.Count > 0 || _text.Trim() != "";
    public string Summary => _ticked.Count > 1 ? $"{_ticked.Count} values" : _ticked.Count == 1 ? _ticked.First() is { Length: > 0 } one ? one : "(blank)" : $"\"{_text.Trim()}\"";

    public bool Matches(string value) => _ticked.Count > 0 ? _ticked.Contains(value.Trim()) : Contains(value);

    /// <summary>Lists what the column holds now. Ticked values come first, also when no song has them any more.</summary>
    public void LoadValues()
    {
        if (!HasList) return;
        Dictionary<string, int> counts = _values(this).GroupBy(v => v.Trim()).ToDictionary(g => g.Key, g => g.Count());
        foreach (string value in _ticked) counts.TryAdd(value, 0);
        _all = counts.OrderByDescending(c => _ticked.Contains(c.Key)).ThenBy(c => c.Key, Natural)
            .Select(c => new FilterValue(c.Key, c.Value, _ticked.Contains(c.Key), Tick)).ToList();
        Notify(nameof(Values));
    }

    /// <summary>Forgets everything without telling the table; the caller does that.</summary>
    internal void Reset()
    {
        _ticked.Clear();
        _text = "";
        Notify("");
    }

    private void Tick(FilterValue value)
    {
        if (value.IsTicked) _ticked.Add(value.Text);
        else _ticked.Remove(value.Text);
        Changed();
    }

    private void Changed()
    {
        foreach (string name in new[] { nameof(IsActive), nameof(ButtonHint) }) Notify(name);
        _changed();
    }

    private bool Contains(string value) => value.Contains(_text.Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>All column filters of one table. A row is shown when it passes every one of them.</summary>
public sealed class ListFilter<T> : Observable where T : IFilterRow
{
    private readonly IReadOnlyCollection<T> _rows;
    private readonly List<(ColumnFilter Filter, Func<T, string> Get)> _columns = [];

    public ListFilter(IReadOnlyCollection<T> rows, params (string Name, bool HasList, Func<T, string> Get)[] columns)
    {
        _rows = rows;
        foreach ((string name, bool hasList, Func<T, string> get) in columns)
            _columns.Add((new ColumnFilter(name, hasList, f => _rows.Where(r => Passes(r, f)).Select(get), Apply), get));
        ClearCommand = new Command(Clear, () => IsActive);
    }

    public ColumnFilter this[string name] => _columns.First(c => c.Filter.Name == name).Filter;
    public ICommand ClearCommand { get; }
    public bool IsActive => _columns.Any(c => c.Filter.IsActive);
    public bool IsEmpty => IsActive && _rows.Count > 0 && !_rows.Any(r => r.IsShown);

    /// <summary>Raised after rows were shown or hidden.</summary>
    public event Action? Changed;

    public void Clear()
    {
        foreach ((ColumnFilter filter, _) in _columns) filter.Reset();
        Apply();
    }

    /// <summary>Decides for a row that is about to join the list.</summary>
    public void Decide(T row) => row.IsShown = Passes(row, null);

    private void Apply()
    {
        foreach (T row in _rows) Decide(row);
        NotifyState();
        Changed?.Invoke();
    }

    public void NotifyState()
    {
        Notify(nameof(IsActive));
        Notify(nameof(IsEmpty));
    }

    private bool Passes(T row, ColumnFilter? except) => _columns.All(c => c.Filter == except || !c.Filter.IsActive || c.Filter.Matches(c.Get(row)));
}
