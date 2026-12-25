# Cvrkode

Klient til [cvrkode](https://cvrkode.dk) til C# og .NET — danske CVR-data i jeres eget system gennem en enkel API.

Virksomheder, produktionsenheder, regnskaber, ejere, datterselskaber, roller, ansatte og målgruppesøgning. Alle data i alle abonnementer. Ingen afhængigheder.

```bash
dotnet add package Cvrkode
```

Kræver .NET 8 eller nyere.

## Kom i gang

Opret en konto på [cvrkode.dk](https://cvrkode.dk/tilmeld.php), og lav en API-nøgle på profilsiden.

```csharp
using Cvrkode;

using var cvr = new CvrkodeClient(Environment.GetEnvironmentVariable("CVRKODE_NOEGLE")!);

var liste = await cvr.VirksomhedAsync("36455071");   // mellemrum og «DK» foran er i orden
if (liste.Count == 0) throw new InvalidOperationException("Registret kender ikke nummeret.");

var v = Virksomhedskort.Af(liste[0]);
Console.WriteLine(v.Navn);        // Rishah ApS
Console.WriteLine(v.Adresse);     // Østerbrogade 226, 1. tv
Console.WriteLine(v.Postnummer);  // 2100
Console.WriteLine(v.By);          // København Ø
Console.WriteLine(v.Aktiv);       // True, hvis virksomheden ikke er ophørt, under konkurs el.lign.
```

`Virksomhedskort.Af()` er en genvej til de felter, de fleste har brug for. Hele svaret står i `liste[0]` som `JsonElement` i Erhvervsstyrelsens eget format.

## Alle kald

| Metode | Kald |
|---|---|
| `TestApiKeyAsync()` | Prøv nøglen. Tæller ikke som et opslag. |
| `VirksomhedAsync(cvr...)` | Op til 10 CVR-numre. |
| `SoegNavnAsync("Rishah")` | Alle ord skal passe. Højst 25. |
| `ProduktionsenhedAsync(p...)` | Op til 10 P-numre. |
| `ProduktionsenhedPaaAdresseAsync("Nybrovej 410 2800")` | Vejnavn, husnummer og postnummer. |
| `RegnskabAsync(cvr, dato, omgjort)` | Regnskaber med dokumenter. |
| `EjereAsync(cvr)` | Legale ejere op gennem kæden, højst fem led. |
| `DatterselskaberAsync(cvr)` | Ejede virksomheder ned gennem kæden. |
| `RollerAsync(cvr, kunAktive)` | Direktion, bestyrelse, stiftere, revisor m.fl. |
| `AnsatteAsync(cvr)` | Ansatte og årsværk pr. måned, kvartal og år. |
| `SoegAsync(filter)` | Målgruppesøgning. |

Felterne og svarene er beskrevet i [dokumentationen](https://cvrkode.dk/dokumentation.php).

### Målgruppesøgning

```csharp
var filter = new Dictionary<string, object?>
{
    ["hovedbranchekoder"] = new[] { "620100", "620200" },
    ["postnumre"] = new[] { 8000, 8200 },
    ["reklamebeskyttet"] = false,
};
var side = await cvr.SoegAsync(filter);
// Næste side:
filter["pagination_token"] = side.GetProperty("pagination_token").ToString();
```

**Reklamebeskyttelse:** Står `reklamebeskyttet` til `true`, har virksomheden frabedt sig henvendelser med henblik på direkte markedsføring. Det er ulovligt at se bort fra det.

## Fejl

Et kald, der ikke lykkes, kaster `CvrkodeException` med en fast `Fejlkode`:

```csharp
try
{
    await cvr.VirksomhedAsync(nummer);
}
catch (CvrkodeException e) when (e.ErMidlertidig)
{
    // for_mange_kald, registret_svarer_ikke, forbindelse eller intern_fejl: prøv igen om lidt
}
catch (CvrkodeException e) when (e.Fejlkode == "noegle_ugyldig")
{
    // nøglen er ukendt eller tilbagekaldt
}
```

Et forkert CVR-nummer (ikke 8 cifre) eller en adresse uden https giver `ArgumentException`, før noget sendes.

Grænsen er 10 kald i sekundet pr. nøgle. Rammer klienten den, venter den selv og prøver én gang til. Opret én klient og del den mellem tråde.

## Sikkerhed

- Nøglen hører hjemme på jeres server.
- Klienten sender kun nøglen over https og følger aldrig en omdirigering.
- cvrkode gemmer ikke de numre, navne og adresser, I slår op — kun antallet af opslag.

## Prøver

Prøverne kører mod en falsk cvrkode, der følger dokumentationen: alle kald, alle fejlkoder, grænsen pr. sekund og et register, der ikke svarer. Den kræver kun Python 3.

```bash
python3 proeve/server.py 8090 &
dotnet run --project tests/Proever
```

## Licens

MIT. Udgivet af Rishah ApS, CVR 36455071, under navnet cvrkode. Spørgsmål: support@cvrkode.dk.
