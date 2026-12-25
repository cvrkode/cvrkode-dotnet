// Prøver mod prøveserveren (proeve/server.py på port 8090). Kræver intet testbibliotek.
// dotnet run --project tests/Proever  — slutkode 0 betyder, at alle prøver bestod.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Cvrkode;

const string Adr = "http://127.0.0.1:8090";
var http = new HttpClient();
var fejl = 0;
var i = 0;

async Task Proev(string navn, Func<Task> p)
{
    i++;
    try { await p(); Console.WriteLine("OK   " + navn); }
    catch (Exception e) { fejl++; Console.WriteLine("FEJL " + navn + ": " + e.Message); }
}

void Sand(bool b, string hvad) { if (!b) throw new Exception(hvad); }

async Task<JsonElement> Sidste() => JsonDocument.Parse(await http.GetStringAsync(Adr + "/_sidste")).RootElement;
async Task<Dictionary<string, string>> Felter() =>
    (await Sidste()).GetProperty("felter").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
async Task<int> Antal() => JsonDocument.Parse(await http.GetStringAsync(Adr + "/_antal")).RootElement.GetProperty("antal").GetInt32();

async Task<CvrkodeException> Fanger(Func<Task> p)
{
    try { await p(); } catch (CvrkodeException e) { return e; }
    throw new Exception("Der skulle være kastet CvrkodeException.");
}

void Afvises(Action a)
{
    try { a(); } catch (ArgumentException) { return; }
    throw new Exception("Der skulle være kastet ArgumentException.");
}

CvrkodeClient Klient(string noegle, int forsoeg = 1) => new(noegle, Adr, TimeSpan.FromSeconds(10), forsoeg);
var cvr = Klient("cvr_test_gyldig");

await Proev("nøglen virker", async () =>
{
    Sand((await cvr.TestApiKeyAsync()).GetProperty("user_id").GetString() == "42", "user_id");
    var s = await Sidste();
    Sand(s.GetProperty("accept").GetString() == "application/json", "accept");
    Sand(s.GetProperty("agent").GetString()!.StartsWith("cvrkode-dotnet/"), "agent");
});

await Proev("virksomhed og kort", async () =>
{
    var l = await cvr.VirksomhedAsync("DK 3645 5071");
    Sand((await Felter())["cvr_nummer"] == "36455071", "nummer sendt");
    var k = Virksomhedskort.Af(l[0]);
    Sand(k == new Virksomhedskort("36455071", "Rishah ApS", "Østerbrogade 226, 1. tv", "", "2100", "København Ø", "KØBENHAVN", "NORMAL", true, false), k.ToString());
});

await Proev("ukendt giver tom liste", async () => Sand((await cvr.VirksomhedAsync("12345678")).Count == 0, "tom"));

await Proev("ulovligt sendes aldrig", async () =>
{
    var foer = await Antal();
    Afvises(() => cvr.VirksomhedAsync("1234"));
    Afvises(() => cvr.VirksomhedAsync(Enumerable.Repeat("36455071", 11).ToArray()));
    Afvises(() => cvr.SoegAsync(new Dictionary<string, object?> { ["branche"] = "620100" }));
    Afvises(() => cvr.RegnskabAsync("36455071", "2024-02-30"));
    Sand(await Antal() == foer, "der blev sendt noget");
});

await Proev("forkert nøgle", async () =>
{
    var e = await Fanger(() => Klient("cvr_forkert").TestApiKeyAsync());
    Sand(e.Fejlkode == "noegle_ugyldig" && e.HttpStatus == 401 && !e.ErMidlertidig, e.Fejlkode);
});

await Proev("ubekræftet mail", async () =>
{
    var e = await Fanger(() => Klient("cvr_test_mail").TestApiKeyAsync());
    Sand(e.Fejlkode == "email_ubekraeftet" && e.HttpStatus == 403, e.Fejlkode);
});

await Proev("429: venter og prøver igen", async () =>
    Sand((await Klient("cvr_test_travl").TestApiKeyAsync()).GetProperty("user_id").GetString() == "42", "svar"));

await Proev("429 uden genforsøg", async () =>
{
    var travl = Klient("cvr_test_travl", 0);
    CvrkodeException? e = null;
    for (var n = 0; n < 2 && e == null; n++)
    {
        try { await travl.TestApiKeyAsync(); } catch (CvrkodeException x) { e = x; }
    }
    Sand(e != null && e.Fejlkode == "for_mange_kald" && e.RetryAfter == 1 && e.ErMidlertidig, "429");
});

await Proev("registret svarer ikke", async () =>
{
    var e = await Fanger(() => cvr.VirksomhedAsync("99999999"));
    Sand(e.Fejlkode == "registret_svarer_ikke" && e.HttpStatus == 503 && e.ErMidlertidig, e.Fejlkode);
});

await Proev("søgning", async () =>
{
    var r = await cvr.SoegAsync(new Dictionary<string, object?>
    {
        ["hovedbranchekoder"] = new object[] { "620100", 620200 },
        ["reklamebeskyttet"] = false,
        ["limit"] = 5,
        ["pagination_token"] = null,
    });
    Sand(r.GetProperty("virksomheder").GetArrayLength() == 1, "antal");
    var f = await Felter();
    Sand(f.Count == 3 && f["hovedbranchekoder"] == "620100,620200" && f["reklamebeskyttet"] == "false" && f["limit"] == "5",
        string.Join(";", f));
});

await Proev("øvrige kald", async () =>
{
    await cvr.RegnskabAsync("36455071", "2024-06-30", true);
    var f = await Felter();
    Sand(f.Count == 3 && f["dato"] == "2024-06-30" && f["omgjort"] == "true", string.Join(";", f));
    await cvr.RollerAsync("36455071", kunAktive: false);
    Sand((await Felter())["aktiv"] == "false", "aktiv");
    await cvr.EjereAsync("36455071");
    Sand((await Sidste()).GetProperty("sti").GetString() == "/api/virksomhed/ejere", "ejere");
    await cvr.DatterselskaberAsync("36455071");
    Sand((await Sidste()).GetProperty("sti").GetString() == "/api/virksomhed/datterselskaber", "datter");
    await cvr.AnsatteAsync("36455071");
    Sand((await Sidste()).GetProperty("sti").GetString() == "/api/virksomhed/ansatte", "ansatte");
    Sand((await cvr.ProduktionsenhedAsync("1004862579", "1004862580")).Count == 2, "p");
    Sand((await cvr.ProduktionsenhedPaaAdresseAsync("Nybrovej 410 2800")).Count == 1, "adresse");
    Sand((await Felter())["adresse"] == "Nybrovej 410 2800", "adresse sendt");
    Sand((await cvr.SoegNavnAsync("Rishah")).Count == 1, "navn");
});

await Proev("https og tom nøgle", () =>
{
    Afvises(() => new CvrkodeClient("cvr_x", "http://cvrkode.dk"));
    Afvises(() => new CvrkodeClient(" "));
    Sand(!cvr.ToString().Contains("cvr_test_gyldig"), "nøgle i ToString");
    return Task.CompletedTask;
});

await Proev("ingen server", async () =>
{
    var e = await Fanger(() => new CvrkodeClient("cvr_x", "http://127.0.0.1:1", TimeSpan.FromSeconds(3)).TestApiKeyAsync());
    Sand(e.Fejlkode == "forbindelse" && e.ErMidlertidig, e.Fejlkode);
});

await Proev("kort: grænsetilfælde", () =>
{
    JsonElement J(string s) => JsonDocument.Parse(s).RootElement;
    Sand(!Virksomhedskort.Af(J("{\"virksomhedMetadata\":{\"sammensatStatus\":\"OPHØRT\"},\"livsforloeb\":[{\"periode\":{\"gyldigTil\":null}}]}")).Aktiv, "ophørt");
    Sand(!Virksomhedskort.Af(J("{\"livsforloeb\":[{\"periode\":{\"gyldigTil\":\"2020-01-01\"}}]}")).Aktiv, "lukket");
    Sand(!Virksomhedskort.Af(J("{}")).Aktiv, "tom");
    Sand(Virksomhedskort.Adresselinje(J("{\"vejnavn\":\"Vej\",\"husnummerFra\":2,\"bogstavFra\":\"A\",\"husnummerTil\":4}")) == "Vej 2A-4", "interval");
    Sand(Virksomhedskort.Adresselinje(J("{\"fritekst\":\"Matr. 7b\"}")) == "Matr. 7b", "fritekst");
    return Task.CompletedTask;
});

Console.WriteLine($"{i} prøver, {fejl} fejl");
return fejl == 0 ? 0 : 1;
