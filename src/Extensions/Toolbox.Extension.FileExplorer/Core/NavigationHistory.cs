#nullable enable

using System;
using System.Collections.Generic;

namespace Toolbox.Extension.FileExplorer.Core;

/// <summary>
/// Tracks Back/Forward directory navigation history for a File Explorer view.
/// </summary>
public sealed class NavigationHistory
{
    private readonly List<string> _entries = new();
    private int _currentIndex = -1;

    public string? CurrentPath => _currentIndex >= 0 && _currentIndex < _entries.Count
        ? _entries[_currentIndex]
        : null;

    public bool CanGoBack => _currentIndex > 0;

    public bool CanGoForward => _currentIndex >= 0 && _currentIndex < _entries.Count - 1;

    public int Count => _entries.Count;

    public void Navigate(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Path cannot be empty.", nameof(path));
        }

        var normalized = FileSystemService.NormalizePath(path);

        if (CurrentPath is not null &&
            string.Equals(CurrentPath, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (_currentIndex < _entries.Count - 1)
        {
            _entries.RemoveRange(_currentIndex + 1, _entries.Count - _currentIndex - 1);
        }

        _entries.Add(normalized);
        _currentIndex = _entries.Count - 1;
    }

    public string? GoBack()
    {
        if (!CanGoBack)
        {
            return null;
        }

        _currentIndex--;
        return _entries[_currentIndex];
    }

    public string? GoForward()
    {
        if (!CanGoForward)
        {
            return null;
        }

        _currentIndex++;
        return _entries[_currentIndex];
    }

    public void Clear()
    {
        _entries.Clear();
        _currentIndex = -1;
    }
}
