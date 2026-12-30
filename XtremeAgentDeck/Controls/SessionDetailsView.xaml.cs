namespace XtremeAgentDeck.Controls;

/// <summary>
/// One session in depth: its facts, its conversation and, when finished, its review. Bind its DataContext to a
/// SessionDetails. It opens at the end of the conversation and follows it as the session goes on, unless you have
/// scrolled up to read.
/// </summary>
public sealed partial class SessionDetailsView : UserControl
{
    /// <summary>How near the end counts as at the end: the last line of a turn.</summary>
    private const double NearEnd = 48;

    private bool _followEnd = true;
    private bool _scrolling;
    private double _lastOffset;

    public SessionDetailsView()
    {
        this.InitializeComponent();
        Conversation.SessionChanged += (_, _) =>
        {
            _followEnd = true;
            ScrollToEnd();
        };
        Scroller.ViewChanged += (_, _) =>
        {
            // Only your own scrolling decides whether the view follows the end: not its own jumps there, and not the
            // conversation growing under it, which leaves the offset where it was.
            var offset = Scroller.VerticalOffset;
            if (!_scrolling && Math.Abs(offset - _lastOffset) > 0.5)
            {
                _followEnd = IsAtEnd;
            }

            _lastOffset = offset;
        };
        Body.SizeChanged += (_, _) =>
        {
            if (_followEnd)
            {
                ScrollToEnd();
            }
        };
    }

    /// <summary>True when the end of the conversation is in view, or the view is past it (a finished session's review).</summary>
    public bool IsAtEnd => Scroller.VerticalOffset >= EndOffset - NearEnd;

    /// <summary>
    /// The offset that puts the end of the conversation at the bottom of the view. A finished session's review comes
    /// after the conversation, a scroll further down.
    /// </summary>
    private double EndOffset
    {
        get
        {
            if (Conversation.ActualHeight <= 0 || Conversation.Visibility == Visibility.Collapsed)
            {
                return Scroller.ScrollableHeight;
            }

            var end = Conversation.TransformToVisual(Body).TransformPoint(new Windows.Foundation.Point(0, Conversation.ActualHeight)).Y + 16;
            return Math.Clamp(end - Scroller.ViewportHeight, 0, Scroller.ScrollableHeight);
        }
    }

    /// <summary>True while the view keeps to the end as the conversation grows.</summary>
    public bool FollowsEnd => _followEnd;

    /// <summary>Brings the end of the conversation to the bottom of the view, once the layout has caught up.</summary>
    public void ScrollToEnd()
    {
        _scrolling = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            Scroller.UpdateLayout();
            Scroller.ChangeView(null, EndOffset, null, disableAnimation: true);
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _scrolling = false);
        });
    }
}
