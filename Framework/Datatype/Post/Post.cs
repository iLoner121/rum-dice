using System.Diagnostics.CodeAnalysis;

namespace RumDice.Framework;

public abstract class Post {
    public Connection Connection { get; }
    public DateTimeOffset Timestamp { get; }

    protected Post(Connection connection, DateTimeOffset timestamp) {
        ArgumentNullException.ThrowIfNull(connection);
        Connection = connection;
        Timestamp = timestamp.ToUniversalTime();
    }

    private Dictionary<Type, object>? _featureTable;

    public T? GetFeature<T>() where T : class => _featureTable?.GetValueOrDefault(typeof(T)) as T;

    public bool TryGetFeature<T>([NotNullWhen(true)] out T? feature) where T : class {
        feature = GetFeature<T>();
        return feature is not null;
    }

    public void SetFeature<T>(T feature) where T : class {
        ArgumentNullException.ThrowIfNull(feature);
        (_featureTable ??= [])[typeof(T)] = feature;
    }
}
