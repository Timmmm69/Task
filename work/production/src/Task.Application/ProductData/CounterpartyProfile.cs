using System.Text.Json;
using System.Text.Json.Serialization;

namespace Task.Application.ProductData;

public enum CounterpartyKind { Unspecified, Organization, Individual }
public enum PaymentMethod { Unspecified, Cash, Transfer, Mixed, Other }
public enum AgreementTerm { Unspecified, Fixed, Indefinite, UntilFulfilled }
public enum Renewal { Unspecified, Provided, NotProvided }

// Child identities are scoped to the parent. The contact version protects the whole
// aggregate, including edits and removals of agreements, in both storage modes.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CounterpartyAgreement(Guid Id, string? Number = null, DateOnly? Signed = null,
    DateOnly? Expires = null, AgreementTerm Term = default, string? Duration = null,
    Renewal Renewal = default, string? Subject = null, string? Person = null, string? Phone = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CounterpartyProfile
{
    public string? FullName { get; init; }
    public CounterpartyKind Kind { get; init; }
    public string? Activity { get; init; }
    public string? TaxId { get; init; }
    public string? City { get; init; }
    public string? Address { get; init; }
    public string? Phones { get; init; }
    public string? License { get; init; }
    public PaymentMethod Payment { get; init; }
    public string? ContactPerson { get; init; }
    public CounterpartyAgreement[] Agreements { get; init; } = [];

    public string Serialize() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    public static CounterpartyProfile Parse(string json)
    {
        var profile = JsonSerializer.Deserialize<CounterpartyProfile>(json, JsonSerializerOptions.Web)
            ?? throw new JsonException();
        profile.Validate();
        return profile;
    }

    public void Validate()
    {
        if (!Enum.IsDefined(Kind) || !Enum.IsDefined(Payment) || Agreements is null ||
            Agreements.Any(x => x is null || x.Id == Guid.Empty || !Enum.IsDefined(x.Term) || !Enum.IsDefined(x.Renewal)) ||
            Agreements.DistinctBy(x => x.Id).Count() != Agreements.Length)
            throw new ArgumentException("Проверьте вид контрагента, форму оплаты и договоры.");
        if (Agreements.Any(x => x.Expires < x.Signed))
            throw new ArgumentException("Окончание договора не может предшествовать заключению.");
        if (Serialize().Length > 500000)
            throw new ArgumentException("Слишком большой объём данных карточки.");
    }

    public static string ShortName(string name)
    {
        name = name.Trim();
        return name.Length <= 100 ? name : name[..(char.IsHighSurrogate(name[99]) ? 99 : 100)].TrimEnd();
    }
}
