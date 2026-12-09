using System;
using System.Collections.Generic;
using Muonium.Peak.Core.Contract;

namespace Muonium.Peak.Core.Playback
{
    /// <summary>What happens when a track ends or the play order runs out.</summary>
    public enum RepeatMode
    {
        /// <summary>Stop at the end of the play order.</summary>
        Off = 0,

        /// <summary>Auto-advance replays the current track. Manual <see cref="PlayQueue.Next"/> / Previous ignore it.</summary>
        One = 1,

        /// <summary>Auto-advance and manual navigation wrap around the play order.</summary>
        All = 2
    }

    /// <summary>
    /// Play list with a cursor, shuffle and repeat. Pure data logic: no Unity types, no IO, no threads.
    /// The play order is either the insertion order (shuffle off) or a permutation of it (shuffle on), while
    /// <see cref="Items"/> always reports insertion order so list indexes in the UI stay stable.
    /// </summary>
    public sealed class PlayQueue
    {
        private readonly List<Track> _tracks = new List<Track>();
        private readonly List<int> _order = new List<int>();
        private readonly Stack<int> _history = new Stack<int>();
        private readonly Random _random;

        private bool _shuffle;
        private int _cursor = -1;

        public PlayQueue()
            : this(null)
        {
        }

        /// <param name="random">Drives shuffle; pass a seeded instance for deterministic tests.</param>
        public PlayQueue(Random random)
        {
            _random = random ?? new Random();
        }

        public RepeatMode Repeat { get; set; }

        /// <summary>
        /// Turning shuffle on reshuffles the play order, moves the current track to the head and clears the
        /// back-history. Turning it off restores insertion order and keeps the current track current.
        /// </summary>
        public bool Shuffle
        {
            get { return _shuffle; }
            set
            {
                if (_shuffle == value)
                {
                    return;
                }

                _shuffle = value;
                ApplyOrder();
            }
        }

        /// <summary>Number of tracks in the queue.</summary>
        public int Count
        {
            get { return _tracks.Count; }
        }

        public bool IsEmpty
        {
            get { return _tracks.Count == 0; }
        }

        /// <summary>Insertion order; unaffected by shuffle.</summary>
        public IReadOnlyList<Track> Items
        {
            get { return _tracks; }
        }

        /// <summary>Index into <see cref="Items"/> of the current track, or -1 when nothing is current.</summary>
        public int CurrentIndex
        {
            get { return _cursor >= 0 && _cursor < _order.Count ? _order[_cursor] : -1; }
        }

        /// <summary>Current track, or null for an empty queue or before the first advance/select.</summary>
        public Track Current
        {
            get
            {
                int index = CurrentIndex;
                return index < 0 ? null : _tracks[index];
            }
        }

        /// <summary>
        /// Appends tracks, skipping null entries. The current track is untouched; the first entry only becomes
        /// current through <see cref="Next"/>, <see cref="TrySelect"/> or a shuffle toggle.
        /// </summary>
        public void AddRange(IEnumerable<Track> tracks)
        {
            if (tracks == null)
            {
                return;
            }

            int added = 0;
            foreach (Track track in tracks)
            {
                if (track == null)
                {
                    continue;
                }

                _tracks.Add(track);
                _order.Add(_tracks.Count - 1);
                added++;
            }

            if (added > 1 && _shuffle)
            {
                ShuffleRange(_order.Count - added, added);
            }
        }

        /// <summary>
        /// Moves one step forward. Returns false when the queue is empty, or when the end was reached with
        /// <see cref="RepeatMode.Off"/>; the cursor is unchanged in both cases.
        /// With <see cref="RepeatMode.One"/> and <paramref name="auto"/> the call returns true while
        /// <see cref="Current"/> stays put, which tells the caller to replay the same track.
        /// </summary>
        public bool Next(bool auto = false)
        {
            if (_order.Count == 0)
            {
                return false;
            }

            if (auto && Repeat == RepeatMode.One && _cursor >= 0)
            {
                return true;
            }

            int next = _cursor + 1;
            if (next < _order.Count)
            {
                PushHistory();
                _cursor = next;
                return true;
            }

            if (Repeat == RepeatMode.All)
            {
                PushHistory();
                _cursor = 0;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Steps back through visited tracks first, then through the play order. Returns false at the head of the
        /// order when <see cref="RepeatMode.Off"/> holds (and always for a single-track queue with repeat off);
        /// the cursor is unchanged then, so the caller may replay the current track instead.
        /// </summary>
        public bool Previous()
        {
            if (_order.Count == 0)
            {
                return false;
            }

            if (_history.Count > 0)
            {
                _cursor = _history.Pop();
                return true;
            }

            if (_cursor > 0)
            {
                _cursor--;
                return true;
            }

            if (Repeat == RepeatMode.All && _order.Count > 1)
            {
                _cursor = _order.Count - 1;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Makes <paramref name="track"/> current and records the move in the back-history. Tracks match by
        /// reference. Returns false when the track is not in the queue.
        /// </summary>
        public bool TrySelect(Track track)
        {
            if (track == null)
            {
                return false;
            }

            int index = _tracks.IndexOf(track);
            if (index < 0)
            {
                return false;
            }

            int position = _order.IndexOf(index);
            if (position < 0)
            {
                return false;
            }

            if (position == _cursor)
            {
                return true;
            }

            PushHistory();
            _cursor = position;
            return true;
        }

        /// <summary>Drops every track together with the cursor and the back-history.</summary>
        public void Clear()
        {
            _tracks.Clear();
            _order.Clear();
            _history.Clear();
            _cursor = -1;
        }

        private void PushHistory()
        {
            if (_cursor >= 0 && _cursor < _order.Count)
            {
                _history.Push(_cursor);
            }
        }

        private void ApplyOrder()
        {
            Track current = Current;

            _history.Clear();
            _order.Clear();
            for (int i = 0; i < _tracks.Count; i++)
            {
                _order.Add(i);
            }

            if (current == null)
            {
                _cursor = -1;
                if (_shuffle)
                {
                    ShuffleRange(0, _order.Count);
                }

                return;
            }

            int index = _tracks.IndexOf(current);
            if (!_shuffle)
            {
                _cursor = index;
                return;
            }

            ShuffleRange(0, _order.Count);
            int position = _order.IndexOf(index);
            if (position > 0)
            {
                Swap(0, position);
            }

            _cursor = 0;
        }

        private void ShuffleRange(int start, int count)
        {
            for (int i = count - 1; i > 0; i--)
            {
                Swap(start + i, start + _random.Next(i + 1));
            }
        }

        private void Swap(int a, int b)
        {
            if (a == b)
            {
                return;
            }

            int tmp = _order[a];
            _order[a] = _order[b];
            _order[b] = tmp;
        }
    }
}
