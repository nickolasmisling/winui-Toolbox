using System;
using System.Collections.Generic;

namespace Toolbox.Extension.TerminalRunner.Core;

/// <summary>
/// Bounded terminal command history buffer supporting Up/Down navigation,
/// draft preservation, and deduplication.
/// </summary>
public sealed class CommandHistoryBuffer
{
    private readonly List<string> _entries = new();
    private int _cursor;
    private string _draftInput = string.Empty;

    public CommandHistoryBuffer(int maxCapacity = 200)
    {
        if (maxCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCapacity), "Capacity must be greater than zero.");
        }

        MaxCapacity = maxCapacity;
        _cursor = 0;
    }

    public int MaxCapacity { get; }

    public int Count => _entries.Count;

    public IReadOnlyList<string> Entries => _entries;

    /// <summary>
    /// Adds a command to the history, deduplicating any prior identical entry
    /// and moving it to the most-recent position.
    /// </summary>
    public void Add(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return;
        }

        string normalized = command.Trim();

        // Deduplicate: remove any prior exact occurrence so Up-arrow recall never repeats stale copies.
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_entries[i], normalized, StringComparison.Ordinal))
            {
                _entries.RemoveAt(i);
            }
        }

        _entries.Add(normalized);

        while (_entries.Count > MaxCapacity)
        {
            _entries.RemoveAt(0);
        }

        ResetNavigation();
    }

    /// <summary>
    /// Navigates backward (older) in history. Saves <paramref name="currentInput"/> as a draft
    /// when starting navigation from the live input line.
    /// Returns <c>null</c> only when the history buffer is empty.
    /// </summary>
    public string? NavigateUp(string currentInput = "")
    {
        if (_entries.Count == 0)
        {
            return null;
        }

        if (_cursor >= _entries.Count)
        {
            _draftInput = currentInput ?? string.Empty;
            _cursor = _entries.Count - 1;
        }
        else if (_cursor > 0)
        {
            _cursor--;
        }

        return _entries[_cursor];
    }

    /// <summary>
    /// Navigates forward (newer) in history. Restores the saved draft when stepping past
    /// the most recent command. Returns <c>null</c> when already at the live input line.
    /// </summary>
    public string? NavigateDown()
    {
        if (_entries.Count == 0 || _cursor >= _entries.Count)
        {
            return null;
        }

        _cursor++;
        if (_cursor >= _entries.Count)
        {
            _cursor = _entries.Count;
            return _draftInput;
        }

        return _entries[_cursor];
    }

    /// <summary>
    /// Resets the navigation cursor back to the live input line and clears the saved draft.
    /// </summary>
    public void ResetNavigation()
    {
        _cursor = _entries.Count;
        _draftInput = string.Empty;
    }

    /// <summary>
    /// Clears all stored commands and resets navigation state.
    /// </summary>
    public void Clear()
    {
        _entries.Clear();
        ResetNavigation();
    }
}
