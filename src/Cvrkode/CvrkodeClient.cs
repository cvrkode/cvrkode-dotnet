using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Cvrkode;

/// <summary>
/// Kastes, når et kald ikke lykkes. Læs den faste kode i <see cref="Fejlkode"/>.
/// Fra cvrkode: ugyldig_forespoergsel, noegle_mangler, noegle_ugyldig, kunde_spaerret,
/// email_ubekraeftet, metode_ikke_tilladt, for_mange_kald, intern_fejl, registret_svarer_ikke.
/// Fra klienten: forbindelse, ugyldigt_svar.
/// Et felt med en form, der ikke kan sendes, giver <see cref="ArgumentException"/>, før noget sendes.
/// </summary>
public sealed class CvrkodeException : Exception
{
    private static readonly string[] Midlertidige = { "for_mange_kald", "registret_svarer_ikke", "forbindelse", "intern_fejl" };

    public CvrkodeException(string fejlkode, string besked, int httpStatus = 0, int? retryAfter = null, Exception? indre = null)
        : base(besked, indre)
    {
        Fejlkode = fejlkode;
        HttpStatus = httpStatus;
        RetryAfter = retryAfter;
    }

    /// <summary>Den faste fejlkode, fx «noegle_ugyldig».</summary>
    public string Fejlkode { get; }

    /// <summary>HTTP-status fra cvrkode. 0, hvis der aldrig kom et svar.</summary>
    public int HttpStatus { get; }

    /// <summary>Sekunder, der skal ventes (kun ved for_mange_kald), ellers null.</summary>
    public int? RetryAfter { get; }

    /// <summary>Kan det betale sig at prøve igen om lidt?</summary>
    public bool ErMidlertidig => Midlertidige.Contains(Fejlkode);
}

/// <summary>
/// Klient til cvrkode — danske CVR-data gennem en enkel API.
/// <code>
/// var cvr = new CvrkodeClient(Environment.GetEnvironmentVariable("CVRKODE_NOEGLE")!);
/// var liste = await cvr.VirksomhedAsync("36455071");
/// Console.WriteLine(Virksomhedskort.Af(liste[0]).Navn);
/// </code>
/// Svarene er i Erhvervsstyrelsens eget format som <see cref="JsonElement"/>.
/// Nøglen hører hjemme på serveren. Klienten må deles mellem tråde.
/// </summary>
public sealed class CvrkodeClient : IDisposable
{
    public const string Version = "1.0.0";
    public const string StandardAdresse = "https://cvrkode.dk";

    private static readonly HashSet<string> Soegefelter = new()
    {
        "hovedbranchekoder", "bibranchekoder", "virksomhedsformer", "postnumre", "kommunekoder",
        "stiftelsesdato_min", "stiftelsesdato_max", "reklamebeskyttet", "kontaktoplysninger",
        "ansatte_min", "ansatte_max", "aarsvaerk_min", "aarsvaerk_max", "limit", "pagination_token",
    };

    private readonly string _noegle;
    private readonly string _adresse;
    private readonly int _forsoegVed429;
    private readonly HttpClient _http;

    /// <param name="noegle">API-nøglen fra profilsiden på cvrkode.dk.</param>
    /// <param name="adresse">Kun til prøver: en anden adresse end https://cvrkode.dk.</param>
    /// <param name="timeout">Hvor længe der højst ventes på et svar. Standard 30 sekunder.</param>
    /// <param name="forsoegVed429">Så mange gange prøves et kald igen ved for_mange_kald. 0 slår det fra.</param>
    public CvrkodeClient(string noegle, string adresse = StandardAdresse, TimeSpan? timeout = null, int forsoegVed429 = 1)
    {
        if (string.IsNullOrWhiteSpace(noegle) || noegle.Any(char.IsWhiteSpace))
            throw new ArgumentException("API-nøglen er tom eller indeholder mellemrum.", nameof(noegle));
        if (!Uri.TryCreate(adresse, UriKind.Absolute, out var u))
            throw new ArgumentException("Adressen er ikke gyldig.", nameof(adresse));
        var lokal = u.Host is "127.0.0.1" or "localhost" or "[::1]" or "::1";
        if (u.Scheme != "https" && !(u.Scheme == "http" && lokal))
            throw new ArgumentException("Adressen skal begynde med https://.", nameof(adresse)); // nøglen sendes aldrig ukrypteret

        _noegle = noegle;
        _adresse = adresse.TrimEnd('/');
        _forsoegVed429 = forsoegVed429;
        // Følger aldrig en omdirigering: nøglen må ikke sendes videre til en anden adresse.
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(30),
        };
    }

    public void Dispose() => _http.Dispose();

    public override string ToString() => $"CvrkodeClient[{_adresse}]"; // nøglen må aldrig stå i en log

    /// <summary>Prøv nøglen. Tæller ikke som et opslag.</summary>
    public Task<JsonElement> TestApiKeyAsync(CancellationToken ct = default) =>
        HentAsync("/api/test/apikey", new(), ct);

    /// <summary>En eller flere virksomheder på CVR-nummer (højst 10). Tom liste, hvis registret ikke kender nummeret.</summary>
    public Task<IReadOnlyList<JsonElement>> VirksomhedAsync(params string[] cvrNumre) => VirksomhedAsync(cvrNumre, default);

    /// <inheritdoc cref="VirksomhedAsync(string[])"/>
    public Task<IReadOnlyList<JsonElement>> VirksomhedAsync(IEnumerable<string> cvrNumre, CancellationToken ct) =>
        ListeAsync("/api/cvr/virksomhed", new() { ["cvr_nummer"] = Numre(cvrNumre, 8, "CVR-nummer", 10) }, ct);

    /// <summary>Søg på navn. Alle ord skal passe. Højst 25.</summary>
    public Task<IReadOnlyList<JsonElement>> SoegNavnAsync(string navn, CancellationToken ct = default)
    {
        var n = (navn ?? "").Trim();
        if (n.Length == 0 || new StringInfo(n).LengthInTextElements > 200)
            throw new ArgumentException("Navnet skal være 1–200 tegn.", nameof(navn));
        return ListeAsync("/api/cvr/virksomhed", new() { ["navn"] = n }, ct);
    }

    /// <summary>En eller flere produktionsenheder på P-nummer (højst 10).</summary>
    public Task<IReadOnlyList<JsonElement>> ProduktionsenhedAsync(params string[] pNumre) =>
        ListeAsync("/api/cvr/produktionsenhed", new() { ["p_nummer"] = Numre(pNumre, 10, "P-nummer", 10) }, default);

    /// <summary>Produktionsenheder på en adresse, fx «Nybrovej 410 2800».</summary>
    public Task<IReadOnlyList<JsonElement>> ProduktionsenhedPaaAdresseAsync(string adresse, CancellationToken ct = default)
    {
        var a = (adresse ?? "").Trim();
        if (a.Length == 0) throw new ArgumentException("Adressen mangler.", nameof(adresse));
        return ListeAsync("/api/cvr/produktionsenhed", new() { ["adresse"] = a }, ct);
    }

    /// <summary>Regnskaber, nyeste først.</summary>
    /// <param name="cvrNummer">Virksomhedens CVR-nummer.</param>
    /// <param name="dato">ÅÅÅÅ-MM-DD: kun regnskaber, hvis periode indeholder datoen.</param>
    /// <param name="omgjort">Også regnskaber, der senere er rettet.</param>
    /// <param name="ct">Afbryder kaldet.</param>
    public Task<IReadOnlyList<JsonElement>> RegnskabAsync(string cvrNummer, string? dato = null, bool omgjort = false, CancellationToken ct = default)
    {
        var f = new Dictionary<string, string> { ["cvr_nummer"] = Numre(new[] { cvrNummer }, 8, "CVR-nummer", 1) };
        if (dato != null)
        {
            if (!DateTime.TryParseExact(dato, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new ArgumentException("Datoen skal skrives som ÅÅÅÅ-MM-DD.", nameof(dato));
            f["dato"] = dato;
        }
        if (omgjort) f["omgjort"] = "true";
        return ListeAsync("/api/cvr/regnskab", f, ct);
    }

    /// <summary>Legale ejere og videre op gennem ejere, der selv er virksomheder.</summary>
    public Task<IReadOnlyList<JsonElement>> EjereAsync(string cvrNummer, CancellationToken ct = default) =>
        EtNummerAsync("/api/virksomhed/ejere", cvrNummer, null, ct);

    /// <summary>De virksomheder, virksomheden ejer, og videre ned.</summary>
    public Task<IReadOnlyList<JsonElement>> DatterselskaberAsync(string cvrNummer, CancellationToken ct = default) =>
        EtNummerAsync("/api/virksomhed/datterselskaber", cvrNummer, null, ct);

    /// <summary>Direktion, bestyrelse m.fl. <paramref name="kunAktive"/> = false giver også tidligere roller.</summary>
    public Task<IReadOnlyList<JsonElement>> RollerAsync(string cvrNummer, bool kunAktive = true, CancellationToken ct = default) =>
        EtNummerAsync("/api/virksomhed/roller", cvrNummer, kunAktive ? null : ("aktiv", "false"), ct);

    /// <summary>Ansatte og årsværk pr. måned, kvartal og år, nyeste først.</summary>
    public Task<IReadOnlyList<JsonElement>> AnsatteAsync(string cvrNummer, CancellationToken ct = default) =>
        EtNummerAsync("/api/virksomhed/ansatte", cvrNummer, null, ct);

    /// <summary>
    /// Målgruppesøgning. Lister må gives som samlinger, sandhedsværdier som bool.
    /// Svaret har pagination_token og virksomheder.
    /// Husk: virksomheder med reklamebeskyttet = true må ikke kontaktes med henblik på direkte markedsføring.
    /// </summary>
    public Task<JsonElement> SoegAsync(IDictionary<string, object?> filter, CancellationToken ct = default)
    {
        var f = new Dictionary<string, string>();
        foreach (var (navn, v) in filter)
        {
            if (!Soegefelter.Contains(navn)) throw new ArgumentException("Ukendt felt i søgningen: " + navn, nameof(filter));
            switch (v)
            {
                case null: break;
                case bool b: f[navn] = b ? "true" : "false"; break;
                case string s: f[navn] = s; break;
                case IEnumerable e: f[navn] = string.Join(",", e.Cast<object>().Select(x => Convert.ToString(x, CultureInfo.InvariantCulture))); break;
                default: f[navn] = Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""; break;
            }
        }
        return HentAsync("/api/virksomhed/soeg", f, ct);
    }

    /* ------------------------------------------------------------------ */

    private Task<IReadOnlyList<JsonElement>> EtNummerAsync(string sti, string cvrNummer, (string, string)? ekstra, CancellationToken ct)
    {
        var f = new Dictionary<string, string> { ["cvr_nummer"] = Numre(new[] { cvrNummer }, 8, "CVR-nummer", 1) };
        if (ekstra is { } e) f[e.Item1] = e.Item2;
        return ListeAsync(sti, f, ct);
    }

    private async Task<IReadOnlyList<JsonElement>> ListeAsync(string sti, Dictionary<string, string> f, CancellationToken ct)
    {
        var data = await HentAsync(sti, f, ct).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Array)
            throw new CvrkodeException("ugyldigt_svar", "Svaret fra cvrkode havde ikke den ventede form.", 200);
        return data.EnumerateArray().ToList();
    }

    private async Task<JsonElement> HentAsync(string sti, Dictionary<string, string> felter, CancellationToken ct)
    {
        var q = string.Join("&", felter.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
        var url = _adresse + sti + (q.Length > 0 ? "?" + q : "");

        HttpResponseMessage svar;
        string krop;
        int? retryAfter;
        for (var forsoeg = 0; ; forsoeg++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _noegle);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.UserAgent.ParseAdd("cvrkode-dotnet/" + Version);
            try
            {
                svar = await _http.SendAsync(req, ct).ConfigureAwait(false);
                krop = await svar.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                throw new CvrkodeException("forbindelse", "cvrkode kunne ikke nås: " + e.Message, indre: e);
            }

            retryAfter = svar.Headers.RetryAfter?.Delta is { } d ? (int)d.TotalSeconds : null;
            if ((int)svar.StatusCode == 429 && forsoeg < _forsoegVed429)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(retryAfter ?? 1, 1, 5)), ct).ConfigureAwait(false);
                continue;
            }
            break;
        }

        var status = (int)svar.StatusCode;
        JsonElement? data = null;
        try
        {
            using var doc = JsonDocument.Parse(krop);
            data = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
        }

        if (status >= 200 && status < 300)
        {
            if (data is not { } ok || (ok.ValueKind != JsonValueKind.Object && ok.ValueKind != JsonValueKind.Array))
                throw new CvrkodeException("ugyldigt_svar", "Svaret fra cvrkode kunne ikke læses.", status);
            return ok;
        }

        string? kode = null, besked = null;
        if (data is { ValueKind: JsonValueKind.Object } o)
        {
            if (o.TryGetProperty("fejl", out var k) && k.ValueKind == JsonValueKind.String) kode = k.GetString();
            if (o.TryGetProperty("besked", out var b) && b.ValueKind == JsonValueKind.String) besked = b.GetString();
        }
        throw new CvrkodeException(kode ?? "ugyldigt_svar", besked ?? $"cvrkode svarede {status}.", status,
            status == 429 ? retryAfter ?? 1 : null);
    }

    private static readonly Regex Rens = new(@"[\s.\-]", RegexOptions.Compiled);

    private static string Numre(IEnumerable<string> ind, int cifre, string navn, int hoejst)
    {
        var liste = (ind ?? Array.Empty<string>()).SelectMany(s => (s ?? "").Split(',')).ToList();
        var maske = new Regex("^[0-9]{" + cifre + "}$");
        var ud = new List<string>();
        foreach (var raa in liste)
        {
            // Mellemrum, punktum, bindestreg og «DK» foran er almindeligt, når et menneske har skrevet nummeret.
            var n = Rens.Replace(raa, "");
            if (n.StartsWith("DK", StringComparison.OrdinalIgnoreCase)) n = n.Substring(2);
            if (!maske.IsMatch(n)) throw new ArgumentException($"{navn} skal være præcis {cifre} cifre.");
            if (!ud.Contains(n)) ud.Add(n);
        }
        if (ud.Count == 0 || liste.Count > hoejst) throw new ArgumentException($"Send mellem 1 og {hoejst} numre.");
        return string.Join(",", ud);
    }
}
