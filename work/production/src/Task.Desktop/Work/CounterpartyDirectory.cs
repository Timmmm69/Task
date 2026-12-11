using Task.Application.ProductData;
using Async = System.Threading.Tasks;

namespace Task.Desktop.Work;

// A company already has an object id, ACL and dependent rows. Adapt its
// existing resource instead of creating a second contact with a different id.
internal static class CounterpartyDirectory
{
    public static DesktopContact AsParty(this DesktopCompany company) =>
        new(company.Id, company.Version, company.Name, CounterpartyProfile.ShortName(company.Name),
            null, company.Notes, company.Status, company.LifecycleState)
        {
            Company = company,
            Profile = (company.Profile ?? new()) with
            {
                Kind = CounterpartyKind.Organization,
                Activity = company.Industry,
                FullName = company.LegalName,
                TaxId = company.TaxIdentifier
            }
        };

    public static async Async.Task<DesktopWorkResult<DesktopContactDetails>> GetPartyAsync(
        this IDesktopContactDetailsClient client, Guid id, CancellationToken token)
    {
        var result = await client.GetContactAsync(id, token);
        if (result is not DesktopWorkResult<DesktopContactDetails>.NotFound || client is not IDesktopCompaniesClient companies)
            return result;
        return Convert(await companies.GetCompanyAsync(id, token));
    }

    public static async Async.Task<DesktopWorkResult<DesktopContactDetails>> UpdatePartyAsync(
        this IDesktopContactDetailsClient client, DesktopContactDetails details, CancellationToken token)
    {
        var party = details.Contact;
        if (party.Company is not { } company || client is not IDesktopCompaniesClient companies)
            return await client.UpdateContactAsync(details, token);
        var profile = party.Profile;
        if (profile.Kind != CounterpartyKind.Organization)
            return new DesktopWorkResult<DesktopContactDetails>.ValidationFailure("Связанная компания должна оставаться организацией.");
        return Convert(await companies.SaveCompanyAsync(company with
        {
            Name = party.DisplayName,
            Notes = party.Notes,
            LegalName = profile.FullName,
            Industry = profile.Activity,
            TaxIdentifier = profile.TaxId,
            Status = party.Status,
            Profile = profile with { Activity = null, FullName = null, TaxId = null }
        }, null, token));
    }

    private static DesktopWorkResult<DesktopContactDetails> Convert(DesktopWorkResult<DesktopCompany> result) => result switch
    {
        DesktopWorkResult<DesktopCompany>.Succeeded saved => new DesktopWorkResult<DesktopContactDetails>.Succeeded(
            new(saved.Value.AsParty(), null), saved.Value.Version),
        DesktopWorkResult<DesktopCompany>.Forbidden => new DesktopWorkResult<DesktopContactDetails>.Forbidden(),
        DesktopWorkResult<DesktopCompany>.Conflict => new DesktopWorkResult<DesktopContactDetails>.Conflict(),
        DesktopWorkResult<DesktopCompany>.AuthenticationFailure => new DesktopWorkResult<DesktopContactDetails>.AuthenticationFailure(),
        DesktopWorkResult<DesktopCompany>.NotFound => new DesktopWorkResult<DesktopContactDetails>.NotFound(),
        DesktopWorkResult<DesktopCompany>.ValidationFailure v => new DesktopWorkResult<DesktopContactDetails>.ValidationFailure(v.Message),
        _ => new DesktopWorkResult<DesktopContactDetails>.ServerUnavailable()
    };
}

public sealed partial class DesktopWorkApiClient
{
    internal async Async.Task<DesktopWorkResult<IReadOnlyList<DesktopContact>>> DirectoryAsync(string query, CancellationToken token)
    {
        var directory = new List<DesktopContact>();
        foreach (var resource in new[] { "contacts", "companies" })
        {
            string? cursor = null;
            var seen = new HashSet<string>();
            do
            {
                var page = await GetPageAsync<DesktopContact>(resource + "?limit=200" + CompanyQuery(query),
                    resource == "contacts" ? MapContact : n => MapCompany(n)?.AsParty(), token, cursor).ConfigureAwait(false);
                if (page is not DesktopWorkResult<IReadOnlyList<DesktopContact>>.Succeeded ok) return page;
                directory.AddRange(ok.Value);
                cursor = ok.NextCursor;
                if (cursor is not null && !seen.Add(cursor)) return new DesktopWorkResult<IReadOnlyList<DesktopContact>>.MalformedResponse();
            } while (cursor is not null);
        }
        return new DesktopWorkResult<IReadOnlyList<DesktopContact>>.Succeeded(directory.DistinctBy(c => c.Id).ToArray());
    }
}
