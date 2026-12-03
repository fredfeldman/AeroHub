namespace AeroHub.Core;

/// <summary>
/// Process-wide, restart-safe sequence for normalized messages. Message IDs embed the
/// sequence, so it must never repeat a value already persisted by an earlier run, and a
/// single shared counter keeps ordering consistent across every message producer.
/// </summary>
public interface IMessageSequence
{
    long Next();
}
