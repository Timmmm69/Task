using System.Collections.ObjectModel;
using System.Globalization;
using Task.Application.ProductData;

namespace Task.Desktop.ViewModels;

public sealed class CounterpartyDraft
{
    public CounterpartyDraft(CounterpartyProfile? source = null)
    {
        if (source is null) return;
        FullName = source.FullName; Kind = (int)source.Kind; Activity = source.Activity;
        TaxId = source.TaxId; City = source.City; Address = source.Address; Phones = source.Phones;
        License = source.License; Payment = (int)source.Payment; ContactPerson = source.ContactPerson;
        foreach (var contract in source.Agreements) Agreements.Add(new(contract));
    }

    public string? FullName { get; set; }
    public int Kind { get; set; }
    public string? Activity { get; set; }
    public string? TaxId { get; set; }
    public string? City { get; set; }
    public string? Address { get; set; }
    public string? Phones { get; set; }
    public string? License { get; set; }
    public int Payment { get; set; }
    public string? ContactPerson { get; set; }
    public ObservableCollection<AgreementDraft> Agreements { get; } = [];
    public static string[] Kinds { get; } = ["Не указано", "Организация", "Частное лицо"];
    public static string[] Payments { get; } = ["Не указана", "Наличная", "Безналичная", "Смешанная", "Другая"];

    public bool HasInput => Agreements.Count > 0 || Kind > 0 || Payment > 0 ||
        new[] { Activity, FullName, TaxId, Phones, Address, City, License, ContactPerson }.Any(x => !string.IsNullOrWhiteSpace(x));
    public IEnumerable<KeyValuePair<string, string?>> Summary => new Dictionary<string, string?>
    {
        ["Полное название"] = FullName,
        ["Вид"] = Kind > 0 ? Kinds[Kind] : null,
        ["Чем занимается"] = Activity,
        ["УНП"] = TaxId,
        ["Город"] = City,
        ["Адрес"] = Address,
        ["Телефоны"] = Phones,
        ["Контактное лицо"] = ContactPerson,
        ["Лицензия"] = License,
        ["Форма оплаты"] = Payment > 0 ? Payments[Payment] : null
    }.Where(x => !string.IsNullOrWhiteSpace(x.Value));

    public CounterpartyProfile Build()
    {
        var result = new CounterpartyProfile
        {
            FullName = FullName,
            Kind = (CounterpartyKind)Kind,
            Activity = Activity,
            TaxId = TaxId,
            City = City,
            Address = Address,
            Phones = Phones,
            License = License,
            Payment = (PaymentMethod)Payment,
            ContactPerson = ContactPerson,
            Agreements = Agreements.Select(x => x.Build()).ToArray()
        };
        result.Validate();
        return result;
    }
}

public sealed class AgreementDraft(CounterpartyAgreement contract) : ViewModelBase
{
    private string? _number = contract.Number, _subject = contract.Subject;
    private int _term = (int)contract.Term;
    private string? _expires = Format(contract.Expires);
    public static string[] Terms { get; } = ["Не указан", "Срочный", "Бессрочный", "До исполнения обязательств"];
    public static string[] Renewals { get; } = ["Не указано", "Предусмотрена", "Не предусмотрена"];
    public string? Number { get => _number; set { _number = value; OnPropertyChanged(nameof(Title)); } }
    public string? Signed { get; set; } = Format(contract.Signed);
    public string? Expires { get => _expires; set { _expires = value; OnPropertyChanged(nameof(Title)); } }
    public int Term { get => _term; set { _term = value; OnPropertyChanged(nameof(Title)); } }
    public string? Duration { get; set; } = contract.Duration;
    public int Renewal { get; set; } = (int)contract.Renewal;
    public string? Subject { get => _subject; set { _subject = value; OnPropertyChanged(nameof(Title)); } }
    public string? Person { get; set; } = contract.Person;
    public string? Phone { get; set; } = contract.Phone;
    public bool Expanded { get; set; }
    public string Title => string.Join(" · ", new[] { string.IsNullOrWhiteSpace(Number) ? "Без номера" : "№ " + Number,
        Subject, Term > 0 ? Terms[Term] : null, string.IsNullOrWhiteSpace(Expires) ? null : "до " + Expires }
        .Where(x => !string.IsNullOrWhiteSpace(x)));
    public IEnumerable<KeyValuePair<string, string?>> Details => new Dictionary<string, string?>
    {
        ["Заключён"] = Signed,
        ["Срок договора"] = Duration,
        ["Пролонгация"] = Renewal > 0 ? Renewals[Renewal] : null,
        ["Контактное лицо"] = Person,
        ["Телефон"] = Phone
    }.Where(x => !string.IsNullOrWhiteSpace(x.Value));
    public CounterpartyAgreement Build() => new(contract.Id, Number, Parse(Signed), Parse(Expires),
        (AgreementTerm)Term, Duration, (Renewal)Renewal, Subject, Person, Phone);
    private static string? Format(DateOnly? value) => value?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    private static DateOnly? Parse(string? value) => string.IsNullOrWhiteSpace(value) ? null :
        DateOnly.TryParseExact(value.Trim(), ["d.M.yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : throw new ArgumentException("Введите дату договора в формате ДД.ММ.ГГГГ.");
}
