using System;
using System.Linq;
using System.Text.Json;

namespace Cvrkode;

/// <summary>De felter, de fleste har brug for, fra én virksomhed i Erhvervsstyrelsens format. Intet netværk.</summary>
public sealed record Virksomhedskort(
    string CvrNummer,
    string Navn,
    string Adresse,
    string CoNavn,
    string Postnummer,
    string By,
    string Kommune,
    string Status,
    bool Aktiv,
    bool Reklamebeskyttet)
{
    private static readonly string[] IkkeAktiv =
        { "ophør", "ophoer", "konkurs", "tvangsopløs", "tvangsoploes", "opløst", "oploest", "slettet" };

    /// <summary>Laver kortet fra én virksomhed fra VirksomhedAsync eller SoegNavnAsync.</summary>
    public static Virksomhedskort Af(JsonElement v)
    {
        var m = Obj(v, "virksomhedMetadata");
        var a = Obj(m, "nyesteBeliggenhedsadresse");
        var status = Felt(m, "sammensatStatus");
        var s = status.ToLowerInvariant();

        var aktiv = false;
        if (!IkkeAktiv.Any(o => s.Length > 0 && s.Contains(o))
            && v.ValueKind == JsonValueKind.Object
            && v.TryGetProperty("livsforloeb", out var liv) && liv.ValueKind == JsonValueKind.Array)
        {
            aktiv = liv.EnumerateArray().Any(l =>
            {
                var p = Obj(l, "periode");
                return p.ValueKind == JsonValueKind.Object && p.TryGetProperty("gyldigTil", out var til)
                       && til.ValueKind == JsonValueKind.Null;
            });
        }

        var by = Felt(a, "postdistrikt");
        if (by.Length == 0) by = Felt(a, "bynavn");
        var co = Felt(a, "conavn");
        if (co.Length == 0) co = Felt(a, "coNavn");
        var rb = v.ValueKind == JsonValueKind.Object && v.TryGetProperty("reklamebeskyttet", out var r)
                 && r.ValueKind == JsonValueKind.True;

        return new Virksomhedskort(Felt(v, "cvrNummer"), Felt(Obj(m, "nyesteNavn"), "navn"), Adresselinje(a), co,
            Felt(a, "postnummer"), by, Felt(Obj(a, "kommune"), "kommuneNavn"), status, aktiv, rb);
    }

    /// <summary>Vejnavn, husnummer, etage og dør på én linje, som på et brev.</summary>
    public static string Adresselinje(JsonElement a)
    {
        var vej = Felt(a, "vejnavn");
        if (vej.Length == 0) return Felt(a, "fritekst");
        var linje = vej;
        var fra = Felt(a, "husnummerFra") + Felt(a, "bogstavFra");
        var til = Felt(a, "husnummerTil") + Felt(a, "bogstavTil");
        if (fra.Length > 0)
        {
            linje += " " + fra;
            if (til.Length > 0 && til != fra) linje += "-" + til;
        }
        var etage = Felt(a, "etage");
        var doer = Felt(a, "sidedoer");
        if (etage.Length > 0) linje += ", " + etage + ".";
        if (doer.Length > 0) linje += (etage.Length == 0 ? ", " : " ") + doer;
        return linje;
    }

    private static JsonElement Obj(JsonElement o, string navn) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(navn, out var v) && v.ValueKind == JsonValueKind.Object
            ? v
            : default;

    private static string Felt(JsonElement o, string navn)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(navn, out var v)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => (v.GetString() ?? "").Trim(),
            JsonValueKind.Number when v.TryGetInt64(out var i) => i.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => "",
        };
    }
}
