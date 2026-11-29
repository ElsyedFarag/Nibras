namespace Nibras.Domain.Common;

/// <summary>انتقال حالة غير مسموح؛ يُترجم في API إلى 409 INVALID_STATE_TRANSITION.</summary>
public sealed class InvalidStateTransitionException(string entity, string from, string to)
    : Exception($"Invalid {entity} state transition: {from} -> {to}.")
{
    public string Entity { get; } = entity;
    public string From { get; } = from;
    public string To { get; } = to;
}
