using System;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace VeKit.Controls
{
    public static class ListBoxAutoScrollBehavior
    {
        private const double BottomTolerance = 2.0;

        public static readonly DependencyProperty AutoScrollToEndProperty =
            DependencyProperty.RegisterAttached(
                "AutoScrollToEnd",
                typeof(bool),
                typeof(ListBoxAutoScrollBehavior),
                new PropertyMetadata(false, OnAutoScrollToEndChanged));

        private static readonly DependencyProperty StateProperty =
            DependencyProperty.RegisterAttached(
                "State",
                typeof(AutoScrollState),
                typeof(ListBoxAutoScrollBehavior),
                new PropertyMetadata(null));

        public static bool GetAutoScrollToEnd(DependencyObject obj)
            => (bool)obj.GetValue(AutoScrollToEndProperty);

        public static void SetAutoScrollToEnd(DependencyObject obj, bool value)
            => obj.SetValue(AutoScrollToEndProperty, value);

        private static void OnAutoScrollToEndChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ListBox listBox)
                return;

            var existingState = listBox.GetValue(StateProperty) as AutoScrollState;
            if (existingState is not null)
            {
                existingState.DetachAll();
                listBox.ClearValue(StateProperty);
            }

            if (e.NewValue is true)
            {
                var state = new AutoScrollState(listBox);
                listBox.SetValue(StateProperty, state);
                state.Initialize();
            }
        }

        private sealed class AutoScrollState
        {
            private readonly ListBox _listBox;
            private ScrollViewer? _scrollViewer;
            private bool _isAtBottom = true;
            private bool _isAutoScrolling;
            private bool _scrollScheduled;

            public AutoScrollState(ListBox listBox)
            {
                _listBox = listBox;
            }

            public void Initialize()
            {
                _listBox.Loaded += OnLoaded;
                _listBox.Unloaded += OnUnloaded;

                if (_listBox.IsLoaded)
                    Attach();
            }

            public void DetachAll()
            {
                _listBox.Loaded -= OnLoaded;
                _listBox.Unloaded -= OnUnloaded;
                Detach();
            }

            private void OnLoaded(object sender, RoutedEventArgs e) => Attach();

            private void OnUnloaded(object sender, RoutedEventArgs e) => Detach();

            private void Attach()
            {
                Detach();

                _scrollViewer = FindDescendant<ScrollViewer>(_listBox);
                if (_scrollViewer is not null)
                {
                    _scrollViewer.ScrollChanged += OnScrollChanged;
                    if (_isAtBottom)
                        ScheduleScrollToBottom();
                }

                ((INotifyCollectionChanged)_listBox.Items).CollectionChanged += OnItemsCollectionChanged;
            }

            private void Detach()
            {
                if (_scrollViewer is not null)
                {
                    _scrollViewer.ScrollChanged -= OnScrollChanged;
                    _scrollViewer = null;
                }

                ((INotifyCollectionChanged)_listBox.Items).CollectionChanged -= OnItemsCollectionChanged;
                _scrollScheduled = false;
            }

            private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
            {
                if (_scrollViewer is null || _isAutoScrolling)
                    return;

                if (Math.Abs(e.ExtentHeightChange) < 0.01 && Math.Abs(e.ViewportHeightChange) < 0.01)
                {
                    _isAtBottom = IsAtBottom(_scrollViewer);
                    return;
                }

                if (_isAtBottom)
                    ScrollToBottomCore();
            }

            private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
            {
                if (e.Action == NotifyCollectionChangedAction.Reset)
                {
                    _isAtBottom = true;
                    ScheduleScrollToBottom();
                    return;
                }

                if (e.Action == NotifyCollectionChangedAction.Add && _isAtBottom)
                    ScheduleScrollToBottom();
            }

            private void ScheduleScrollToBottom()
            {
                if (_scrollScheduled || _scrollViewer is null)
                    return;

                _scrollScheduled = true;
                _listBox.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    _scrollScheduled = false;
                    if (_isAtBottom)
                        ScrollToBottomCore();
                }));
            }

            private void ScrollToBottomCore()
            {
                if (_scrollViewer is null)
                    return;

                _isAutoScrolling = true;
                try
                {
                    _scrollViewer.ScrollToEnd();
                }
                finally
                {
                    _isAutoScrolling = false;
                }
            }

            private static bool IsAtBottom(ScrollViewer scrollViewer)
                => scrollViewer.ScrollableHeight <= 0
                    || scrollViewer.VerticalOffset >= scrollViewer.ScrollableHeight - BottomTolerance;

            private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
            {
                var count = VisualTreeHelper.GetChildrenCount(root);
                for (var i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(root, i);
                    if (child is T target)
                        return target;

                    var nested = FindDescendant<T>(child);
                    if (nested is not null)
                        return nested;
                }

                return null;
            }
        }
    }
}
