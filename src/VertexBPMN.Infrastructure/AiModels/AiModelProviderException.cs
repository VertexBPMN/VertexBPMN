namespace VertexBPMN.Infrastructure.AiModels;

public sealed class AiModelProviderException(AiModelProviderFailure failure, TimeSpan? retryAfter = null)
	: Exception(failure switch
	{
		AiModelProviderFailure.Authentication => "Der Anbieter hat die Zugangsdaten abgewiesen.",
		AiModelProviderFailure.Network => "Der Modellanbieter ist nicht erreichbar.",
		AiModelProviderFailure.Timeout => "Das Zeitlimit des Modellaufrufs wurde überschritten.",
		AiModelProviderFailure.ModelNotFound => "Das konfigurierte Modell wurde nicht gefunden.",
		AiModelProviderFailure.RateLimit => "Das Aufruflimit des Modellanbieters ist erreicht.",
		AiModelProviderFailure.InvalidResponse => "Der Anbieter hat keine gültige Modellantwort geliefert.",
		AiModelProviderFailure.ResponseTooLarge => "Die Modellantwort überschreitet das Größenlimit.",
		_ => "Der Modellanbieter konnte die Anfrage nicht verarbeiten."
	})
{
	public AiModelProviderFailure Failure { get; } = failure;
	public TimeSpan? RetryAfter { get; } = retryAfter;
}
