using System.Globalization;
using Task.Application.Calendar;

namespace Task.Desktop.ViewModels;

public sealed class RepeatDay(string name, int number, Action changed) : ViewModelBase
{
    private bool _selected;
    public string Name => name;
    public int Number => number;
    public bool Selected { get => _selected; set { if (SetProperty(ref _selected, value)) changed(); } }
}

public sealed class RepeatEditor : ViewModelBase
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly string[] Nouns = ["понедельник", "вторник", "среду", "четверг", "пятницу", "субботу", "воскресенье"];
    private static readonly string[] Ordinals = ["первый", "второй", "третий", "четвёртый", "пятый"];
    private static readonly string[] Feminine = ["первую", "вторую", "третью", "четвёртую", "пятую"];
    private static readonly string[] Neuter = ["первое", "второе", "третье", "четвёртое", "пятое"];
    private DateOnly? _date;
    private int _index, _unit = 1, _termination;
    private string _interval = "1", _count = "5", _preview = "";
    private DateTime? _until;
    private bool _updating;
    public event Action? Changed;
    public RepeatPattern? Original { get; private set; }
    public bool Modified { get; private set; }
    public RepeatEditor()
    {
        Days = new[] { "Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс" }.Select((s, i) => new RepeatDay(s, i + 1, Update)).ToArray();
        SetDate(null, true);
    }
    public RepeatDay[] Days { get; }
    public string[] Choices { get; private set; } = [];
    public string[] Units { get; } = ["День", "Неделя", "Месяц по числу", "Год", "Месяц по дню недели"];
    public string[] Terminations { get; } = ["Без ограничения", "До даты включительно", "После N повторений"];
    public int Index { get => _index; set { if (!_updating && value >= 0 && SetProperty(ref _index, value)) Update(); } }
    public int Unit { get => _unit; set { if (value >= 0 && SetProperty(ref _unit, value)) Update(); } }
    public int Termination { get => _termination; set { if (value >= 0 && SetProperty(ref _termination, value)) Update(); } }
    public string Interval { get => _interval; set { if (SetProperty(ref _interval, value)) Update(); } }
    public string Count { get => _count; set { if (SetProperty(ref _count, value)) Update(); } }
    public DateTime? Until { get => _until; set { if (SetProperty(ref _until, value)) Update(); } }
    public bool Custom => Index == 7;
    public bool Weekly => Unit == 1;
    public bool HasUntil => Termination == 1;
    public bool HasCount => Termination == 2;
    public string Preview { get => _preview; private set => SetProperty(ref _preview, value); }
    private static int Iso(DateOnly date) => ((int)date.DayOfWeek + 6) % 7 + 1;
    public void SetDate(DateOnly? date, bool force = false)
    {
        if (!force && _date == date) return;
        _updating = true;
        _date = date;
        var day = date ?? DateOnly.FromDateTime(DateTime.Today);
        int i = Iso(day) - 1, ordinal = (day.Day - 1) / 7;
        var each = i is 2 or 4 or 5 ? "каждую" : i == 6 ? "каждое" : "каждый";
        var nth = (i is 2 or 4 or 5 ? Feminine : i == 6 ? Neuter : Ordinals)[ordinal];
        Choices = ["Однократно", "Ежедневно", "По будням (пн–пт)", $"Еженедельно ({each} {Nouns[i]})",
            $"Ежемесячно ({nth} {Nouns[i]})", $"Ежемесячно ({day.Day}-го числа)",
            $"Ежегодно ({day.ToString("d MMMM", Russian)})", "Настроить…"];
        if (!Custom) foreach (var d in Days) d.Selected = d.Number == i + 1;
        OnPropertyChanged(nameof(Choices));
        OnPropertyChanged(nameof(Index));
        _updating = false;
        Refresh();
    }

    public void Load(RepeatPattern? rule)
    {
        Original = rule;
        Modified = false;
        _updating = true;
        _index = rule == null ? 0 : 7;
        if (rule != null)
        {
            Unit = rule.Frequency switch { "daily" when rule.Weekdays.Length == 0 => 0, "monthly" => rule.WeekOfMonth.HasValue ? 4 : 2, "yearly" => 3, _ => 1 };
            Interval = rule.Interval.ToString();
            foreach (var d in Days) d.Selected = rule.Weekdays.Contains(d.Number);
            Termination = rule.Until.HasValue ? 1 : rule.Count.HasValue ? 2 : 0;
            Until = rule.Until?.ToDateTime(default);
            Count = (rule.Count ?? 5).ToString();
        }
        OnPropertyChanged(nameof(Index));
        _updating = false;
        Refresh();
    }

    public RepeatPattern? Build()
    {
        if (!Modified && Original != null) return Original;
        if (Index == 0) return null;
        var day = _date ?? throw new ArgumentException("Выберите дату начала повторений.");
        var unit = Index switch { 1 => 0, 2 or 3 => 1, 4 => 4, 5 => 2, 6 => 3, _ => Unit };
        var frequency = unit switch { 0 => "daily", 1 => "weekly", 3 => "yearly", _ => "monthly" };
        int number = 1, count = 0;
        if (Custom && (!int.TryParse(Interval, out number) || number is < 1 or > 999))
            throw new ArgumentException("Укажите интервал от 1 до 999.");
        if (Custom && HasCount && (!int.TryParse(Count, out count) || count < 1))
            throw new ArgumentException("Укажите количество повторений.");
        if (Custom && HasUntil && (Until is null || DateOnly.FromDateTime(Until.Value) < day))
            throw new ArgumentException("Проверьте дату окончания повторений.");
        int[] weekdays = Index == 2 ? [1, 2, 3, 4, 5] : Custom && Weekly
            ? Days.Where(d => d.Selected).Select(d => d.Number).ToArray() : unit is 1 or 4 ? [Iso(day)] : [];
        if (unit == 1 && weekdays.Length == 0) throw new ArgumentException("Выберите дни недели.");
        return new(frequency, number, weekdays, unit is 2 or 3 ? [day.Day] : [], unit == 3 ? day.Month : null,
            unit == 4 ? (day.Day - 1) / 7 + 1 : null, day,
            Custom && HasUntil ? DateOnly.FromDateTime(Until!.Value) : null, Custom && HasCount ? count : null);
    }

    private void Update()
    {
        if (_updating) return;
        Modified = true;
        Refresh();
        Changed?.Invoke();
    }

    private void Refresh()
    {
        foreach (var name in new[] { nameof(Custom), nameof(Weekly), nameof(HasCount), nameof(HasUntil) }) OnPropertyChanged(name);
        try
        {
            var rule = Build();
            Preview = rule == null ? "" : string.Join("  ·  ", rule.Preview().Where(d => d >= _date).Take(4).Select(d => d.ToString("d MMM yyyy", Russian)));
        }
        catch (ArgumentException e) { Preview = e.Message; }
    }
}
