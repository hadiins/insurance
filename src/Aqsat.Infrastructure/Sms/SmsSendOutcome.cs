namespace Aqsat.Infrastructure.Sms;

/// <summary>What a provider can say about one send. Only <see cref="Failed"/> is safe to retry on
/// another panel; <see cref="Ambiguous"/> (timeout, unreadable 2xx reply) may already have been
/// delivered, and a second panel would send the customer the same SMS twice.</summary>
public enum SmsSendOutcome
{
    Sent = 1,
    Failed = 2,
    Ambiguous = 3,
}
