using Toolbox.Contracts;

namespace Toolbox.App.Services;

public sealed class EventBus : IEventBus
{
    private readonly object _sync = new();
    private readonly Dictionary<string, List<Subscription>> _subscriptions = new(StringComparer.OrdinalIgnoreCase);
    private readonly IExtensionLogger? _logger;

    public EventBus(IExtensionLogger? logger = null)
    {
        _logger = logger;
    }

    public IDisposable Subscribe<T>(string topic, Action<T> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        ArgumentNullException.ThrowIfNull(handler);

        var subscription = new Subscription(topic, typeof(T), payload =>
        {
            if (payload is T typed)
            {
                handler(typed);
            }
        }, RemoveSubscription);

        lock (_sync)
        {
            if (!_subscriptions.TryGetValue(topic, out var list))
            {
                list = new List<Subscription>();
                _subscriptions[topic] = list;
            }

            list.Add(subscription);
        }

        return subscription;
    }

    public void Publish<T>(string topic, T payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);

        List<Subscription> snapshot;
        lock (_sync)
        {
            if (!_subscriptions.TryGetValue(topic, out var list) || list.Count == 0)
            {
                return;
            }

            snapshot = list.ToList();
        }

        foreach (var sub in snapshot)
        {
            if (!sub.PayloadType.IsAssignableFrom(typeof(T)))
            {
                continue;
            }

            try
            {
                sub.Invoke(payload);
            }
            catch (Exception ex)
            {
                _logger?.Error("EventBus", $"Unhandled exception in subscriber for topic '{topic}'.", ex);
            }
        }
    }

    private void RemoveSubscription(Subscription subscription)
    {
        lock (_sync)
        {
            if (_subscriptions.TryGetValue(subscription.Topic, out var list))
            {
                list.Remove(subscription);
                if (list.Count == 0)
                {
                    _subscriptions.Remove(subscription.Topic);
                }
            }
        }
    }

    private sealed class Subscription : IDisposable
    {
        private readonly Action<object?> _callback;
        private readonly Action<Subscription> _onDispose;
        private int _disposed;

        public Subscription(string topic, Type payloadType, Action<object?> callback, Action<Subscription> onDispose)
        {
            Topic = topic;
            PayloadType = payloadType;
            _callback = callback;
            _onDispose = onDispose;
        }

        public string Topic { get; }

        public Type PayloadType { get; }

        public void Invoke(object? payload) => _callback(payload);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _onDispose(this);
            }
        }
    }
}
