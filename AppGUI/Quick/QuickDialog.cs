using static Ck3MapGen.AppGUI.LaunchUi;

namespace Ck3MapGen.AppGUI;

/// <summary>
/// The frame every "edit one Quick choice in detail" dialog shares: the race mix, the governments,
/// and whatever mix comes next. A fixed-width column on the app's drawn caption
/// (<see cref="ChromeForm"/>), an intro line, the dialog's own rows, and a footer with a reset link
/// on the left and Cancel / Done on the right. The window is as tall as its content comes to.
///
/// A subclass lays out its rows in <see cref="ArrangeContent"/>, puts them back to the generator's
/// own in <see cref="ResetContent"/>, and may refuse Done in <see cref="CanFinish"/>. The model it
/// edits is its own business: each one edits a copy the page takes back on Done.
/// </summary>
internal abstract class QuickDialog : ChromeForm
{
    protected const int Gutter = 22;

    /// <summary>The content column's width, in 96-dpi pixels.</summary>
    private readonly int _inner;

    protected readonly Canvas Sheet = new();
    protected readonly Label Intro;
    protected readonly TextLink ResetLink;
    protected readonly PillButton CancelPill;
    protected readonly PillButton DonePill;

    /// <param name="title">The caption.</param>
    /// <param name="id">The prefix of the footer controls' names, for UI automation ("raceMix" → raceMixDone).</param>
    /// <param name="intro">The line under the caption saying what the dialog decides.</param>
    /// <param name="inner">The column width at 96 dpi.</param>
    protected QuickDialog(string title, string id, string intro, int inner = 580)
    {
        _inner = inner;
        Intro = MakeLabel(intro, Small, Theme.TextDim, wrap: true);
        ResetLink = new TextLink { Name = id + "Reset", LinkFont = Small };
        CancelPill = new PillButton { Name = id + "Cancel", Text = "Cancel", Kind = PillKind.Secondary, MinWidth = 96 };
        DonePill = new PillButton { Name = id + "Done", Text = "Done", Kind = PillKind.Primary, MinWidth = 96 };

        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Ui;
        AcceptButton = DonePill;
        CancelButton = CancelPill;
        CancelPill.DialogResult = DialogResult.Cancel;

        ResetLink.Click += (_, _) => ResetContent();
        DonePill.Click += (_, _) =>
        {
            if (!CanFinish()) return;
            BeforeDone();
            DialogResult = DialogResult.OK;
            Close();
        };

        Sheet.Controls.AddRange([Intro, ResetLink, CancelPill, DonePill]);
        Sheet.Layout += (_, _) =>
        {
            // The load-time measure of the wrapped labels comes out too tall, so the window follows
            // what the content really came to (see InspirationDialog, which found it). After this
            // layout, not inside it: WinForms drops a resize asked for from within one.
            // Nothing before the window exists: the subclass is still building its rows then
            // (this constructor runs first), and OnLoad lays it all out anyway.
            if (!IsHandleCreated) return;
            int height = Arrange(Sheet.ClientSize.Width);
            if (height != Sheet.ClientSize.Height) BeginInvoke(Refit);
        };
        Sheet.Paint += (_, e) => PaintContent(e.Graphics);

        Controls.Add(Sheet);

        // Added last so they dock first: the caption row on top, a hairline under it. No icon — a
        // dialog of the main window, which already shows it.
        ShowIcon = false;
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border });
        Controls.Add(CaptionBar = new TitleBar(this));
    }

    protected int S(int logical) => LaunchUi.S(this, logical);

    // ------------------------------------------------------------------ for subclasses

    /// <summary>
    /// Places the dialog's own controls between the intro and the footer, starting at
    /// <paramref name="y"/> in a column <paramref name="w"/> wide at <paramref name="x"/>, and
    /// returns where the footer goes (leave the gap above it in).
    /// </summary>
    protected abstract int ArrangeContent(int x, int y, int w);

    /// <summary>Puts everything back to the generator's own, controls included.</summary>
    protected abstract void ResetContent();

    /// <summary>Whether Done may close the dialog; grey Done out too, so this is only a guard.</summary>
    protected virtual bool CanFinish() => true;

    /// <summary>Last tidying of the model before the page takes it back.</summary>
    protected virtual void BeforeDone() { }

    /// <summary>Anything drawn on the body itself, under the controls (dots, rules).</summary>
    protected virtual void PaintContent(Graphics g) { }

    /// <summary>The control that has focus when the dialog opens.</summary>
    protected virtual Control? FirstFocus => null;

    /// <summary>Lays everything out again and repaints the body: call it when the model changes.</summary>
    protected void Relayout()
    {
        Sheet.PerformLayout();
        Sheet.Invalidate();
    }

    // ------------------------------------------------------------------ frame

    /// <summary>Sized once the window knows its DPI: the column, and as tall as the rows come to.</summary>
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Refit();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Theme.ApplyTitleBar(this);
        FirstFocus?.Focus();
    }

    /// <summary>
    /// By how far the content and the body differ, not by adding up the rows above it: the drawn
    /// frame hands the system caption's height to the client area on top of the caption row, so
    /// "content + caption row" came out a system caption too tall.
    /// </summary>
    private void Refit()
    {
        if (IsDisposed) return;
        int width = S(_inner) + 2 * S(Gutter);
        int delta = Arrange(width) - Sheet.ClientSize.Height;
        if (delta != 0 || ClientSize.Width != width) ClientSize = new Size(width, ClientSize.Height + delta);
    }

    /// <summary>Places everything for a client width and returns the height it came to.</summary>
    private int Arrange(int width)
    {
        int x = S(Gutter);
        int w = width - 2 * x;
        int y = S(16);

        y += StepPanel.Place(Intro, x, y, w) + S(14);
        y = ArrangeContent(x, y, w);

        DonePill.Location = new Point(x + w - DonePill.Width, y);
        CancelPill.Location = new Point(DonePill.Left - S(8) - CancelPill.Width, y);
        ResetLink.Location = new Point(x - S(2), y + (DonePill.Height - ResetLink.Height) / 2);
        return y + DonePill.Height + S(16);
    }

    /// <summary>A panel that paints without flicker, for anything drawn under the rows.</summary>
    protected sealed class Canvas : Panel
    {
        public Canvas()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Background;
            DoubleBuffered = true;
            ResizeRedraw = true;
        }
    }
}
