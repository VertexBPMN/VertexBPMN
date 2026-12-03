namespace VertexBPMN.Infrastructure.AiModels;

public sealed class AiModelUsageException(AiModelUsageFailure failure) : Exception(failure switch
{
	AiModelUsageFailure.UnknownFeature => "Die Modellierungsfunktion ist unbekannt.",
	AiModelUsageFailure.ReservedFeature => "Die Chat-Funktion ist für eine spätere Freigabe reserviert.",
	AiModelUsageFailure.UnknownConnection => "Die Modellverbindung wurde nicht gefunden.",
	AiModelUsageFailure.UnknownBinding => "Die Modellzuordnung wurde nicht gefunden.",
	AiModelUsageFailure.InvalidConnection => "Verbindungsart und Modellprotokoll passen nicht zusammen.",
	AiModelUsageFailure.DisabledConnection => "Die Modellverbindung ist ausgeschaltet.",
	AiModelUsageFailure.LocalOnly => "Dieser Mandant erlaubt nur lokale Modelle.",
	AiModelUsageFailure.ConsentRequired => "Für dieses Cloud-Modell ist die Einwilligung in die Datenübermittlung erforderlich.",
	AiModelUsageFailure.StaleConsent => "Die Verbindung wurde geändert. Bitte prüfen und erneut bestätigen.",
	AiModelUsageFailure.BoundKindChange => "Vor dem Wechsel der Verbindungsart die bestehenden Zuordnungen lösen.",
	AiModelUsageFailure.InvalidSubject => "Die Identität des Administrators ist ungültig.",
	_ => "Die Nutzung des Modells ist gesperrt."
})
{
	public AiModelUsageFailure Failure { get; } = failure;
}
