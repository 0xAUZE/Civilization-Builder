using System;
using System.Collections.Generic;

// Static publish/subscribe hub that decouples every system from every other.
// Publish a struct event; any subscriber that registered for that type receives it.
// Use struct events (not classes) to avoid per-publish heap allocations.
//
// Usage:
//   Subscribe:   EventBus.Subscribe<TickEvent>(OnTick);
//   Publish:     EventBus.Publish(new TickEvent(tickCount));
//   Unsubscribe: EventBus.Unsubscribe<TickEvent>(OnTick);  // call in OnDestroy
public static class EventBus
{
    private static readonly Dictionary<Type, Delegate> _handlers = new();

    public static void Subscribe<T>(Action<T> handler)
    {
        var type = typeof(T);
        _handlers[type] = _handlers.TryGetValue(type, out var existing)
            ? Delegate.Combine(existing, handler)
            : handler;
    }

    public static void Unsubscribe<T>(Action<T> handler)
    {
        var type = typeof(T);
        if (!_handlers.TryGetValue(type, out var existing)) return;

        var updated = Delegate.Remove(existing, handler);
        if (updated == null)
            _handlers.Remove(type);
        else
            _handlers[type] = updated;
    }

    public static void Publish<T>(T gameEvent)
    {
        if (_handlers.TryGetValue(typeof(T), out var handler))
            ((Action<T>)handler).Invoke(gameEvent);
    }

    // Call on scene unload (GameManager.OnDestroy) to prevent stale subscriptions
    // from a previous play session carrying over in the Editor
    public static void Clear() => _handlers.Clear();
}
