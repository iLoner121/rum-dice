namespace RumDice.Framework;

internal sealed class CallHistory(DispatchType type, int capacity) {
    internal sealed class Frame(Call entry, Frame? parent) {
        internal volatile Call Entry = entry;
        internal Frame? Parent { get; } = parent;
    }

    private readonly List<Frame> _prefix = [];
    private long _last;
    internal Guid TraceId { get; } = Guid.NewGuid();
    internal DispatchType RootType { get; } = type;
    internal bool IsTruncated => Volatile.Read(ref _last) > capacity;

    internal Context Enter(CallType type, string handlerId, Dictionary<string, object?>? extra = null,
        Context? parent = null) {
        var caller = parent?.FrameFor(this);
        lock (_prefix) {
            var entry = new Call(++_last, caller?.Entry.Id, type, handlerId,
                extra?.GetValueOrDefault(nameof(Call.InlineName)) as string, CallStatusType.Running);
            var frame = new Frame(entry, caller);
            if (_prefix.Count < capacity)
                _prefix.Add(frame);
            return new Context(this, frame, extra);
        }
    }

    internal void Finish(Frame frame, CallStatusType status) {
        lock (_prefix) {
            if (frame.Entry.Status == CallStatusType.Running)
                frame.Entry = frame.Entry with { Status = status };
        }
    }

    internal bool TryGet(Frame current, long id, out Call? entry) {
        lock (_prefix) {
            entry = id > 0 && id <= _prefix.Count ? _prefix[(int)id - 1].Entry : null;
            for (var frame = current; frame != null && frame.Entry.Id > _prefix.Count; frame = frame.Parent) {
                if (frame.Entry.Id == id)
                    entry = frame.Entry;
            }
            return entry != null;
        }
    }

    internal IReadOnlyList<Call> Snapshot(Frame current) {
        lock (_prefix) {
            var entries = _prefix.ConvertAll(f => f.Entry);
            for (var frame = current; frame != null && frame.Entry.Id > _prefix.Count; frame = frame.Parent)
                entries.Add(frame.Entry);
            entries.Reverse(_prefix.Count, entries.Count - _prefix.Count);
            return entries.AsReadOnly();
        }
    }
}
