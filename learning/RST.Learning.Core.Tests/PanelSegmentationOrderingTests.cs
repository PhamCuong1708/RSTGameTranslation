using System;
using System.Collections.Generic;
using System.Linq;
using RSTGameTranslation.Learning.Core.Models;
using RSTGameTranslation.Learning.Core.RegionTranslate;
using Xunit;

namespace RSTGameTranslation.Learning.Core.Tests;

public sealed class PanelSegmentationOrderingTests
{
    private static byte[] CreateSyntheticMangaPage(int width, int height, params (int X, int Y, int W, int H)[] panelBoxes)
    {
        // White page background (255)
        byte[] gray = new byte[width * height];
        Array.Fill(gray, (byte)255);

        foreach (var (px, py, pw, ph) in panelBoxes)
        {
            int x0 = Math.Clamp(px, 0, width - 1);
            int y0 = Math.Clamp(py, 0, height - 1);
            int x1 = Math.Clamp(px + pw, 0, width - 1);
            int y1 = Math.Clamp(py + ph, 0, height - 1);

            // Fill interior with light manga screentone/artwork pixels so panel has realistic ink density
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    bool isBorder = x <= x0 + 2 || x >= x1 - 3 || y <= y0 + 2 || y >= y1 - 3;
                    if (isBorder)
                        gray[y * width + x] = 20;
                    else if ((x + y) % 7 == 0)
                        gray[y * width + x] = 140;
                }
            }
        }

        return gray;
    }

    [Fact]
    public void Regression_TallRightPanelAndNarrowLeftNarrationPanel_ReadsEntireRightPanelFirst_AndSplitsOkayAndHey()
    {
        // Synthetic grayscale page matching the exact real-world 2-panel manga layout:
        // - Left narrow panel:  X=16..248, Y=16..760
        // - Vertical white gutter: X=248..288 (40px)
        // - Right wide panel:   X=288..944, Y=16..760
        const int pageW = 960;
        const int pageH = 780;
        byte[] gray = CreateSyntheticMangaPage(pageW, pageH,
            (16, 16, 232, 744),   // Left narrow panel
            (288, 16, 656, 744)); // Right large panel

        var panels = MangaPanelSegmenter.DetectAndSortPanels(gray, pageW, pageH, ReadingDirection.RightToLeft);
        Assert.Equal(2, panels.Count);
        // Panel 1 MUST be the Right panel, Panel 2 MUST be the Left panel
        Assert.True(panels[0].Bounds.X > panels[1].Bounds.X);

        var lines = new List<OcrLineBox>
        {
            // === RIGHT PANEL (Panel 1) ===
            // Far right top bubble
            new("SO THEN SHE'S THE TYPE", 770, 40, 155, 16),
            new("THAT REALLY TAKES", 775, 60, 145, 16),
            new("HER TIME, RIGHT?", 780, 80, 135, 16),

            // Upper-mid right bubble
            new("OH, YEAH THAT'S RIGHT!", 600, 42, 145, 16),
            new("SHE FOCUSES ON IT UNTIL", 598, 62, 150, 16),
            new("SHE COLLAPSES INTO A", 602, 82, 142, 16),
            new("PANTING MESS.", 620, 102, 105, 16),

            // Mid-right bubble
            new("THAT'S WHY SHE CAN", 455, 50, 125, 16),
            new("ONLY GO AT IT ON", 460, 70, 115, 16),
            new("THE WEEKENDS.", 468, 90, 100, 16),

            // Two adjacent bubbles side-by-side inside the right panel ("OKAY..." on right, "HEY..." on left, 16px gap)
            new("OKAY, SO THEN ON FRIDAY'S", 490, 195, 170, 16),
            new("SHE'D BE READY AND RARING", 490, 215, 170, 16),
            new("TO GET HOME AS SOON AS", 495, 235, 160, 16),
            new("SHE CAN! NO DOUBT!", 505, 255, 140, 16),

            new("HEY, ISN'T THIS CHARACTER", 304, 198, 170, 16), // 16px gap from OKAY (304+170=474 -> 490)
            new("LIKE, WAY EASIER TO GET", 308, 218, 162, 16),
            new("INTO THAN YOU THOUGHT?", 308, 238, 162, 16),

            // Bottom bubble of RIGHT panel (Y=540..610 — LOWER than Left panel's narration box at Y=340!)
            new("Y-YOU'RE RIGHT...!", 580, 540, 150, 16),
            new("SHE DOESN'T SEEM LIKE A", 570, 560, 170, 16),
            new("DOWNER-TYPE AT ALL!", 575, 580, 160, 16),

            // === LEFT PANEL (Panel 2) ===
            // Narration box at Y=340..420 (HIGHER Y than "Y-YOU'RE RIGHT...!" in Right panel!)
            new("CHARACTER IS DRAWN OUT BY", 32, 340, 196, 16),
            new("THE MOST EXTREME SITUATIONS", 30, 360, 200, 16),
            new("-- THAT TRUTH OF CREATING", 34, 380, 192, 16),
            new("MANGA WAS TAUGHT TO HER BY", 32, 400, 196, 16),
            new("HER EDITOR. IN OTHER WORDS...", 30, 420, 200, 16),

            // Bottom narration box in Left panel
            new("IT WAS ALL HER", 58, 620, 140, 16),
            new("EDITOR'S FAULT.", 55, 640, 146, 16),
        };

        var ordered = SpeechBubbleGrouper.GroupAndSort(lines, ReadingDirection.Auto, "en", isKnownWord: null, detectedPanels: panels);

        // Find key items
        int idxOkay = ordered.ToList().FindIndex(b => b.Text.Contains("OKAY, SO THEN ON FRIDAY'S"));
        int idxHey = ordered.ToList().FindIndex(b => b.Text.Contains("HEY, ISN'T THIS CHARACTER"));
        int idxRightBottom = ordered.ToList().FindIndex(b => b.Text.Contains("Y-YOU'RE RIGHT"));
        int idxLeftNarration = ordered.ToList().FindIndex(b => b.Text.Contains("CHARACTER IS DRAWN OUT"));
        int idxLeftEditorFault = ordered.ToList().FindIndex(b => b.Text.Contains("IT WAS ALL HER EDITOR'S FAULT"));

        Assert.True(idxOkay >= 0);
        Assert.True(idxHey >= 0);
        Assert.True(idxRightBottom >= 0);
        Assert.True(idxLeftNarration >= 0);
        Assert.True(idxLeftEditorFault >= 0);

        // 1) "OKAY..." and "HEY..." MUST be two separate bubbles, with OKAY before HEY (Right -> Left)
        Assert.NotEqual(idxOkay, idxHey);
        Assert.True(idxOkay < idxHey, $"Expected OKAY ({idxOkay}) before HEY ({idxHey})");

        // 2) ALL bubbles of Panel 1 (including bottom "Y-YOU'RE RIGHT...!") MUST precede Panel 2 ("CHARACTER IS DRAWN OUT...")
        Assert.Equal(1, ordered[idxOkay].PanelIndex);
        Assert.Equal(1, ordered[idxHey].PanelIndex);
        Assert.Equal(1, ordered[idxRightBottom].PanelIndex);
        Assert.Equal(2, ordered[idxLeftNarration].PanelIndex);
        Assert.Equal(2, ordered[idxLeftEditorFault].PanelIndex);

        Assert.True(idxRightBottom < idxLeftNarration,
            $"Right panel bottom ({idxRightBottom}) MUST come before Left panel narration ({idxLeftNarration})");
        Assert.True(idxLeftNarration < idxLeftEditorFault,
            $"Left panel narration ({idxLeftNarration}) MUST come before 'IT WAS ALL HER EDITOR'S FAULT.' ({idxLeftEditorFault})");

        // 3) Continuous 1-based dialogue numbering across panels
        Assert.Equal(Enumerable.Range(1, ordered.Count).ToArray(), ordered.Select(b => b.Index).ToArray());
    }

    [Fact]
    public void TwoTopPanelsAndOneBottomPanel_OrdersTopRightThenTopLeftThenBottom()
    {
        var panels = MangaPanelSegmenter.SortPanelsInReadingOrder(new[]
        {
            new RectD(20, 420, 760, 340),  // Bottom wide panel
            new RectD(20, 20, 360, 360),   // Top-Left panel
            new RectD(420, 20, 360, 360),  // Top-Right panel
        }, ReadingDirection.RightToLeft);

        Assert.Equal(3, panels.Count);
        Assert.Equal(420, panels[0].Bounds.X); // Panel 1: Top-Right
        Assert.Equal(20, panels[1].Bounds.X);  // Panel 2: Top-Left
        Assert.Equal(420, panels[2].Bounds.Y); // Panel 3: Bottom (never jumps into top row)

        var lines = new List<OcrLineBox>
        {
            new("BOTTOM PANEL LINE", 300, 480, 180, 16),
            new("TOP LEFT LINE", 100, 120, 140, 16),
            new("TOP RIGHT LINE", 500, 180, 150, 16), // Lower Y than Top-Left, but in Top-Right panel!
        };

        var ordered = SpeechBubbleGrouper.GroupAndSort(lines, ReadingDirection.RightToLeft, "en", detectedPanels: panels);
        Assert.Equal(3, ordered.Count);
        Assert.Equal("TOP RIGHT LINE", ordered[0].Text);
        Assert.Equal(1, ordered[0].PanelIndex);
        Assert.Equal("TOP LEFT LINE", ordered[1].Text);
        Assert.Equal(2, ordered[1].PanelIndex);
        Assert.Equal("BOTTOM PANEL LINE", ordered[2].Text);
        Assert.Equal(3, ordered[2].PanelIndex);
    }

    [Fact]
    public void SinglePanelOrUnsegmentedImage_FallsBackToExistingSinglePanelBehavior()
    {
        // Uniform game-like noisy image with no gutters -> DetectAndSortPanels returns empty
        byte[] gameFrame = new byte[400 * 300];
        for (int i = 0; i < gameFrame.Length; i++)
            gameFrame[i] = (byte)((i * 37) % 180 + 30);

        var detected = MangaPanelSegmenter.DetectAndSortPanels(gameFrame, 400, 300, ReadingDirection.RightToLeft);
        Assert.Empty(detected);

        var lines = new List<OcrLineBox>
        {
            new("RIGHT BUBBLE", 260, 50, 110, 16),
            new("LEFT BUBBLE", 40, 50, 110, 16),
        };

        var withoutPanels = SpeechBubbleGrouper.GroupAndSort(lines, ReadingDirection.RightToLeft, "en");
        var withEmptyPanels = SpeechBubbleGrouper.GroupAndSort(lines, ReadingDirection.RightToLeft, "en", detectedPanels: detected);
        var withSinglePanel = SpeechBubbleGrouper.GroupAndSort(lines, ReadingDirection.RightToLeft, "en",
            detectedPanels: new[] { new PanelRect(1, new RectD(0, 0, 400, 300)) });

        Assert.Equal(withoutPanels.Select(b => b.Text), withEmptyPanels.Select(b => b.Text));
        Assert.Equal(withoutPanels.Select(b => b.Text), withSinglePanel.Select(b => b.Text));
        Assert.All(withEmptyPanels, b => Assert.Equal(0, b.PanelIndex));
        Assert.All(withSinglePanel, b => Assert.Equal(0, b.PanelIndex));
    }
}
