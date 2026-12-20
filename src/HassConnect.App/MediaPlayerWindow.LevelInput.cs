using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace HassConnect.App;

public sealed partial class MediaPlayerWindow
{
    // Volume follows the drag. Seeking waits for the user to finish choosing a position.
    private sealed class MediaLevelInput
    {
        private readonly Slider _slider;
        private readonly DispatcherQueueTimer _timer;
        private readonly Func<double, Task> _commit;
        private readonly Action<double> _display;
        private readonly bool _live;
        private bool _pointerDown;
        private bool _syncing;
        private bool _committing;
        private double? _pending;
        private int _generation;
        private long _acceptRemoteAfter;

        internal MediaLevelInput(Slider slider, DispatcherQueue dispatcher, Func<double, Task> commit,
            Action<double> display, bool live = false)
        {
            _slider = slider;
            _commit = commit;
            _display = display;
            _live = live;
            _timer = dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(live ? 80 : 180);
            _timer.IsRepeating = false;
            _timer.Tick += (_, _) => Commit();
            slider.ValueChanged += (_, args) =>
            {
                if (_syncing || !slider.IsEnabled) return;
                _pending = args.NewValue;
                _display(args.NewValue);
                if (_live)
                {
                    // Keep the first deadline even when input arrives faster than the timer.
                    if (!_timer.IsRunning) _timer.Start();
                }
                else ScheduleSeek();
            };
            slider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => BeginPointer()), true);
            PointerEventHandler finish = (_, _) => FinishPointer();
            slider.AddHandler(UIElement.PointerReleasedEvent, finish, true);
            slider.AddHandler(UIElement.PointerCanceledEvent, finish, true);
            slider.AddHandler(UIElement.PointerCaptureLostEvent, finish, true);
        }

        internal void Update(double max, double value, bool enabled)
        {
            if (_slider.IsEnabled != enabled)
            {
                _slider.IsEnabled = enabled;
                if (!enabled) Reset();
            }
            if (_pointerDown || _pending is not null || _committing || Environment.TickCount64 < _acceptRemoteAfter) return;
            _syncing = true;
            try
            {
                _slider.Maximum = max;
                _slider.Value = Math.Clamp(value, 0, max);
                _display(value);
            }
            finally { _syncing = false; }
        }

        internal void Reset()
        {
            _generation++;
            _timer.Stop();
            _pointerDown = false;
            _pending = null;
            _committing = false;
            _acceptRemoteAfter = 0;
        }

        internal void BeginPointer()
        {
            _pointerDown = true;
            if (!_live) _timer.Stop();
        }

        internal void FinishPointer()
        {
            _pointerDown = false;
            if (_live) Commit();
            else ScheduleSeek();
        }

        private void ScheduleSeek()
        {
            _timer.Stop();
            if (!_pointerDown && !_committing && _pending is not null) _timer.Start();
        }

        private async void Commit()
        {
            _timer.Stop();
            if (!_slider.IsEnabled || _committing || (!_live && _pointerDown) || _pending is not { } value) return;
            var generation = _generation;
            _pending = null;
            _committing = true;
            try { await _commit(value); }
            finally
            {
                if (generation == _generation)
                {
                    _committing = false;
                    if (_live)
                    {
                        // Ignore a poll that still reports the previous level while the player catches up.
                        _acceptRemoteAfter = Environment.TickCount64 + 500;
                        // A timer tick or release during the write already made the latest value due.
                        if (_pending is not null && !_timer.IsRunning) Commit();
                    }
                    else ScheduleSeek();
                }
            }
        }
    }
}
