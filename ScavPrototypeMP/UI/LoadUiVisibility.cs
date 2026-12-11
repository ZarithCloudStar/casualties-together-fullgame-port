using System;
using System.Collections.Generic;

namespace Together;

internal sealed class LoadUiVisibility<T> where T : class {
    readonly Dictionary<T, bool> previous = new();
    readonly Func<T, bool> exists, isVisible;
    readonly Action<T, bool> setVisible;

    internal LoadUiVisibility(Func<T, bool> exists, Func<T, bool> isVisible, Action<T, bool> setVisible) {
        this.exists = exists;
        this.isVisible = isVisible;
        this.setVisible = setVisible;
    }

    internal void Suppress(T root) {
        if (!exists(root)) return;
        bool visible = isVisible(root);
        previous.TryAdd(root, visible);
        if (visible) setVisible(root, false);
    }

    internal void Forget(T root) {
        if (root != null) previous.Remove(root);
    }

    internal void Restore() {
        foreach (var root in previous)
            if (exists(root.Key) && isVisible(root.Key) != root.Value)
                setVisible(root.Key, root.Value);
        previous.Clear();
    }
}
