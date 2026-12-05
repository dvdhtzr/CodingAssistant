namespace CodingAssistant.Application.Observatory;

/// <summary>Safe readiness only; never returns key material or creates a key.</summary>
public interface IObservatoryKeyStatus
{
    bool IsAvailable();
}
