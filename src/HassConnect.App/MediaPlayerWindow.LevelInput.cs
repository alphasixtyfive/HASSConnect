using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace HassConnect.App;

public sealed partial class MediaPlayerWindow
{
    // Keep remote state from interrupting a drag, and coalesce arrow-key changes into one request.
    private sealed class MediaLevelInput
    {
        private readonly Slider _slider;
        private readonly DispatcherQueueTimer _timer;
        private readonly Func<double, Task> _commit;
        private readonly Action<double> _display;
        private bool _pointerDown;
        private bool _syncing;
        private bool _committing;
        private double? _pending;
        private int _generation;

        internal MediaLevelInput(Slider slider, DispatcherQueue dispatcher, Func<double, Task> commit,
            Action<double> display)
        {
            _slider = slider;
            _commit = commit;
            _display = display;
            _timer = dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(180);
            _timer.IsRepeating = false;
            _timer.Tick += Commit;
            slider.ValueChanged += (_, args) =>
            {
                if (_syncing || !slider.IsEnabled) return;
                _pending = args.NewValue;
                _display(args.NewValue);
                ScheduleCommit();
            };
            slider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
            {
                _pointerDown = true;
                _timer.Stop();
            }), handledEventsToo: true);
            slider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(FinishPointer), handledEventsToo: true);
            slider.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(FinishPointer), handledEventsToo: true);
            slider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(FinishPointer), handledEventsToo: true);
        }

        internal void Update(double max, double value, bool enabled)
        {
            if (_slider.IsEnabled != enabled)
            {
                _slider.IsEnabled = enabled;
                if (!enabled) Reset();
            }
            if (_pointerDown || _pending is not null || _committing) return;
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
        }

        private void FinishPointer(object sender, PointerRoutedEventArgs args)
        {
            _pointerDown = false;
            ScheduleCommit();
        }

        private void ScheduleCommit()
        {
            _timer.Stop();
            if (!_pointerDown && !_committing && _pending is not null) _timer.Start();
        }

        private async void Commit(DispatcherQueueTimer sender, object args)
        {
            if (!_slider.IsEnabled || _pointerDown || _pending is not { } value) return;
            var generation = _generation;
            _pending = null;
            _committing = true;
            try { await _commit(value); }
            finally
            {
                if (generation == _generation)
                {
                    _committing = false;
                    ScheduleCommit();
                }
            }
        }
    }
}
