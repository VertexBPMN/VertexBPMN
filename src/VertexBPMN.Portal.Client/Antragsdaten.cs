using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace VertexBPMN.Portal.Credit;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class Antragsdaten
{
    [Required(ErrorMessage = "Bitte den Vornamen eingeben.")]
    public string Vorname { get; set; } = "";
    [Required(ErrorMessage = "Bitte den Nachnamen eingeben.")]
    public string Nachname { get; set; } = "";
    [Required(ErrorMessage = "Bitte eine E-Mail-Adresse eingeben."), EmailAddress(ErrorMessage = "Die E-Mail-Adresse ist ungültig.")]
    public string Email { get; set; } = "";
    [Phone(ErrorMessage = "Die Telefonnummer ist ungültig.")]
    public string? Telefon { get; set; }
    [Required(ErrorMessage = "Bitte das Beschäftigungsverhältnis eingeben.")]
    [JsonPropertyName("beschaeftigungsverhaeltnis")]
    public string Beschaeftigung { get; set; } = "";
    [Range(typeof(decimal), "0.01", "999999999", ParseLimitsInInvariantCulture = true, ErrorMessage = "Bitte ein positives Nettoeinkommen angeben.")]
    public decimal Nettoeinkommen { get; set; }
    [Range(typeof(decimal), "0.01", "999999999", ParseLimitsInInvariantCulture = true, ErrorMessage = "Bitte einen positiven Kreditbetrag angeben.")]
    public decimal Kreditbetrag { get; set; }
    [Range(1, 600, ErrorMessage = "Die Laufzeit muss zwischen 1 und 600 Monaten liegen.")]
    public int Laufzeit { get; set; }
    [Required(ErrorMessage = "Bitte den Verwendungszweck angeben.")]
    public string Verwendungszweck { get; set; } = "";
    [JsonRequired]
    public bool UnterlagenVollstaendig { get; set; }
    public string? Bemerkungen { get; set; }

    public Dictionary<string, object?> Variablen() => new(StringComparer.Ordinal)
    {
        ["vorname"] = Vorname, ["nachname"] = Nachname, ["email"] = Email,
        ["telefon"] = Telefon, ["beschaeftigungsverhaeltnis"] = Beschaeftigung,
        ["nettoeinkommen"] = Nettoeinkommen, ["kreditbetrag"] = Kreditbetrag,
        ["laufzeit"] = Laufzeit, ["verwendungszweck"] = Verwendungszweck,
        ["unterlagenVollstaendig"] = UnterlagenVollstaendig, ["bemerkungen"] = Bemerkungen
    };
}
