using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace Stickies_Window
{
    // Makes a code block a solid rectangle.
    //
    // The text box can only color the background behind characters, so a line of code is dark only as far as its
    // text goes, and an empty line has nothing to color. To get a rectangle, every line of a code block is padded
    // at the end with invisible non-breaking spaces (U+00A0) up to the same width, and empty lines inside a block get
    // a full row of them. Those padding characters are the only ones this file ever adds or removes: a real space
    // typed by you is never touched, and pasted non-breaking spaces from web pages are turned into normal spaces.
    //
    // Because the padding is real text it is taken out again wherever text leaves the note: Copy, Cut and Save as
    // .txt (see CopySafe and StripPadding). A pass fixes the padding a moment after you stop typing, and again when
    // the note is resized.
    //
    // Undo: padding fixes are made without being recorded in Undo. While you type inside a line they cancel out
    // exactly (one character typed, one padding character fewer), so Undo keeps working. Anything that changes the
    // length more (Enter, pasting, resizing the note) would leave Undo pointing at the wrong places, so the Undo
    // history is cleared after such a fix.
    partial class NoteForm
    {
        const char Pad = '\u00A0';

        bool padAll;                      // the next pass looks at every code block, not only the one at the caret
        int padStableLen = -1;            // length of the note when the last pass finished
        int lastCodeWidth;                // note width when the blocks were last padded
        int pasteFrom, pasteTo;           // range just pasted, to be tidied by the next pass

        // ---------- small pure helpers ----------
        public static string StripPadding(string s)
        {
            return s == null ? null : s.Replace("\u00A0", "");
        }

        // Where a position ends up when `delta` characters are inserted (or removed) at `at`.
        // A caret exactly at the insertion point stays in front of the new characters.
        static int ShiftPos(int pos, int at, int delta)
        {
            if (delta > 0) return pos > at ? pos + delta : pos;
            if (delta < 0 && pos > at) return pos - Math.Min(-delta, pos - at);
            return pos;
        }

        // How many padding characters a line needs so that it is `columns` characters wide
        static int PadNeeded(double contentPx, int columns, double charW)
        {
            double missing = columns * charW - contentPx;
            return missing <= 0 ? 0 : (int)Math.Floor(missing / charW + 0.01);
        }

        static List<int> LineStarts(string t)
        {
            var starts = new List<int>();
            starts.Add(0);
            for (int i = 0; i < t.Length; i++) if (t[i] == '\n') starts.Add(i + 1);
            return starts;
        }

        // ---------- scheduling ----------
        void OnCodeResize(object sender, EventArgs e)
        {
            if (Width != lastCodeWidth) { lastCodeWidth = Width; ScheduleCodeAll(); }
        }

        void ScheduleCodeAll()
        {
            padAll = true;
            ScheduleCode();
        }

        // What runs a moment after you stop typing: padding first, then the colors
        void RunCodePass()
        {
            bool all = padAll;
            padAll = false;
            try { NormalizeCode(all); }
            catch (Exception ex) { Log.Write("code padding: " + ex.GetType().Name + ": " + ex.Message); }
            HighlightBlockAtCaret();
        }

        // ---------- editing the padding ----------
        void PadInsert(int at, int count, ref int cs, ref int ce, ref int edits)
        {
            text.Select(at, 0);
            text.SelectedText = new string(Pad, count);
            CodeFormat(at, count, CodeText, false);
            cs = ShiftPos(cs, at, count);
            ce = ShiftPos(ce, at, count);
            edits++;
        }

        void PadDelete(int at, int count, ref int cs, ref int ce, ref int edits)
        {
            text.Select(at, count);
            text.SelectedText = "";
            cs = ShiftPos(cs, at, -count);
            ce = ShiftPos(ce, at, -count);
            edits++;
        }

        // Character width and number of columns that fit the note, measured on a real line of code
        bool MeasureCode(List<int> starts, bool[] isCode, string t, out double charW, out int cols)
        {
            charW = 0;
            cols = 0;
            for (int k = 0; k < starts.Count; k++)
            {
                if (!isCode[k]) continue;
                int ls = starts[k], le = k + 1 < starts.Count ? starts[k + 1] - 1 : t.Length;
                int len = 0;
                while (ls + len < le && t[ls + len] != Pad && t[ls + len] != '\t' && len < 24) len++;
                if (len < 4) continue;
                if (text.GetLineFromCharIndex(ls) != text.GetLineFromCharIndex(ls + len - 1)) continue;
                int x0 = text.GetPositionFromCharIndex(ls).X;
                int x1 = text.GetPositionFromCharIndex(ls + len).X;
                charW = (x1 - x0) / (double)len;
                if (charW < 2) continue;
                double limit = text.ClientSize.Width - S(10);
                cols = (int)Math.Floor((limit - x0) / charW) - 2;       // a little room, so a padded line never wraps
                return cols >= 6;
            }
            return false;
        }

        // mode 0: take all padding away (flat blocks); 1: pad to `cols` columns; 2: keep the padding that is there
        void PadLine(List<int> starts, int k, string t, int mode, double charW, int cols,
            ref int cs, ref int ce, ref int edits, ref bool wrapped)
        {
            int ls = starts[k];
            int le = k + 1 < starts.Count ? starts[k + 1] - 1 : t.Length;
            string line = t.Substring(ls, le - ls);
            int trail = 0;
            while (trail < line.Length && line[line.Length - 1 - trail] == Pad) trail++;
            int contentLen = line.Length - trail;

            // padding that ended up inside the text (typed after the padding): take it out
            int i = contentLen - 1;
            while (i >= 0)
            {
                if (line[i] != Pad) { i--; continue; }
                int j = i;
                while (j > 0 && line[j - 1] == Pad) j--;
                int len = i - j + 1;
                PadDelete(ls + j, len, ref cs, ref ce, ref edits);
                line = line.Remove(j, len);
                contentLen -= len;
                i = j - 1;
            }
            le = ls + contentLen + trail;

            int want = trail;
            if (mode == 0) want = 0;
            else if (mode == 1)
            {
                want = 0;
                bool longLine = contentLen > 0 && text.GetLineFromCharIndex(ls) != text.GetLineFromCharIndex(ls + contentLen - 1);
                if (!longLine)
                {
                    double px = text.GetPositionFromCharIndex(ls + contentLen).X - text.GetPositionFromCharIndex(ls).X;
                    want = PadNeeded(px, cols, charW);
                }
            }

            int diff = want - trail;
            if (diff > 0) PadInsert(le, diff, ref cs, ref ce, ref edits);
            else if (diff < 0) PadDelete(le + diff, -diff, ref cs, ref ce, ref edits);

            if (want > 0 && text.GetLineFromCharIndex(ls) != text.GetLineFromCharIndex(ls + contentLen + want - 1)) wrapped = true;
        }

        // Tidies what was just pasted: non-breaking spaces inside the code (web pages use them for indenting) become
        // normal spaces, and empty lines between code lines get filled so the block has no holes
        void PrepareRange(int from, int to, bool fillGaps, ref int cs, ref int ce, ref int edits)
        {
            string t = text.Text;
            to = Math.Min(to, t.Length);
            if (from >= to) return;
            List<int> st = LineStarts(t);
            int n = st.Count;
            int first = -1, last = -1;
            for (int k = 0; k < n; k++)
            {
                int ls = st[k], le = k + 1 < n ? st[k + 1] - 1 : t.Length;
                if (le < from || ls > to) continue;
                if (IsCodeLine(ls)) { if (first < 0) first = k; last = k; }
            }
            if (first < 0) return;

            for (int k = last; k >= first; k--)
            {
                int ls = st[k], le = k + 1 < n ? st[k + 1] - 1 : t.Length;
                string line = t.Substring(ls, le - ls);
                if (line.Trim().Length == 0)
                {
                    // an empty line between code lines: make it part of the block
                    if (fillGaps && k > first && k < last && !IsCodeLine(ls) && line.Length == 0)
                        PadInsert(ls, 1, ref cs, ref ce, ref edits);
                    continue;
                }
                int trail = 0;
                while (trail < line.Length && line[line.Length - 1 - trail] == Pad) trail++;
                for (int i = line.Length - trail - 1; i >= 0; i--)
                {
                    if (line[i] != Pad) continue;
                    text.Select(ls + i, 1);
                    text.SelectedText = " ";
                    edits++;
                }
            }
        }

        // The pass: pad (or unpad) the code blocks
        void NormalizeCode(bool all)
        {
            if (codeBusy || IsDisposed || text.TextLength == 0 || !text.IsHandleCreated || text.Composing) return;
            bool rect = Store.Config.CodeRectangle;
            bool pasted = pasteTo > pasteFrom;
            if (!pasted)
            {
                if (!all && !CaretInCode()) return;
                if (!rect && text.Text.IndexOf(Pad) < 0) return;       // nothing to add, nothing to take away
            }

            int ss, sl;
            Point view = SaveView(out ss, out sl);
            int cs = ss, ce = ss + sl;
            int edits = 0;
            bool doAll = all || pasted;
            codeBusy = true;
            TomUndo(TomSuspend);
            try
            {
                if (pasted)
                {
                    int pf = pasteFrom, pt = pasteTo;
                    pasteFrom = pasteTo = 0;
                    PrepareRange(pf, pt, rect, ref cs, ref ce, ref edits);
                }

                string t = text.Text;
                List<int> starts = LineStarts(t);
                int n = starts.Count;
                var isCode = new bool[n];
                int ci = 0;
                for (int i = 0; i < n; i++) if (starts[i] <= cs) ci = i;

                if (doAll)
                {
                    for (int i = 0; i < n; i++) isCode[i] = IsCodeLine(starts[i]);
                }
                else
                {
                    if (!IsCodeLine(starts[ci])) return;
                    isCode[ci] = true;
                    for (int i = ci - 1; i >= 0 && IsCodeLine(starts[i]); i--) isCode[i] = true;
                    for (int i = ci + 1; i < n && IsCodeLine(starts[i]); i++) isCode[i] = true;
                }

                bool any = false;
                for (int i = 0; i < n; i++) if (isCode[i]) { any = true; break; }
                if (!any) return;

                for (int attempt = 0; attempt < 4; attempt++)
                {
                    if (attempt > 0) { t = text.Text; starts = LineStarts(t); }
                    double charW = 0;
                    int cols = 0;
                    int mode = 0;
                    if (rect) mode = MeasureCode(starts, isCode, t, out charW, out cols) ? 1 : 2;
                    cols -= attempt;                                     // each retry leaves one more column free
                    bool wrapped = false;
                    for (int k = n - 1; k >= 0; k--)
                        if (isCode[k]) PadLine(starts, k, t, mode, charW, cols, ref cs, ref ce, ref edits, ref wrapped);
                    if (!wrapped || mode != 1) break;
                }

                int lenEnd = text.TextLength;
                // keep Undo only when the fixes cancelled out exactly (typing inside a line); otherwise it would
                // point at the wrong places
                if (edits > 0 && lenEnd != padStableLen) text.ClearUndo();
                padStableLen = lenEnd;
            }
            finally
            {
                TomUndo(TomResume);
                codeBusy = false;
                RestoreView(view, cs, ce - cs);
            }
        }

        // ---------- pasting ----------
        // Paste as usual, then let the next pass tidy what came in
        void PasteText()
        {
            int from = text.SelectionStart;
            text.Paste();
            int to = text.SelectionStart;
            if (to > from)
            {
                pasteFrom = from;
                pasteTo = to;
                ScheduleCodeAll();
            }
        }

        // Ctrl+Shift+V: the text on the clipboard becomes a code block, empty lines and all
        public void PasteAsCode()
        {
            string s;
            try { s = Clipboard.ContainsText() ? Clipboard.GetText(TextDataFormat.UnicodeText) : null; }
            catch { return; }
            if (string.IsNullOrEmpty(s)) return;
            s = s.Replace("\r\n", "\n").Replace('\r', '\n').Replace(Pad, ' ').Trim('\n');
            if (s.Length == 0) return;

            string t = text.Text;
            int ss = text.SelectionStart, sl = text.SelectionLength;
            int selEnd = ss + sl;
            bool atLineStart = ss == 0 || t[ss - 1] == '\n';
            bool atLineEnd = selEnd >= t.Length || t[selEnd] == '\n';
            string body = (atLineStart ? "" : "\n") + s + (atLineEnd ? "" : "\n");
            int caret = ss + body.Length - (atLineEnd ? 0 : 1);
            try
            {
                codeBusy = true;
                ReplaceStyled(ss, sl, body, true, caret);
            }
            finally
            {
                codeBusy = false;
                ScheduleCodeAll();
            }
        }

        // ---------- copy and cut: the padding stays in the note ----------
        public void CopySafe(bool cut)
        {
            if (cut) text.Cut(); else text.Copy();
            try { CleanClipboardPadding(); }
            catch (Exception ex) { Log.Write("copy cleanup: " + ex.Message); }
        }

        // The plain text on the clipboard loses the padding (so pasting into another program gives clean code);
        // the rich text keeps it (so pasting into another note keeps the look)
        void CleanClipboardPadding()
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    IDataObject d = Clipboard.GetDataObject();
                    string txt = d == null ? null : d.GetData(DataFormats.UnicodeText) as string;
                    if (txt == null || txt.IndexOf(Pad) < 0) return;
                    var o = new DataObject();
                    string rtf = d.GetData(DataFormats.Rtf) as string;
                    if (rtf != null) o.SetData(DataFormats.Rtf, rtf);
                    o.SetData(DataFormats.UnicodeText, StripPadding(txt));
                    Clipboard.SetDataObject(o, true);
                    return;
                }
                catch { Thread.Sleep(40); }
            }
        }
    }
}
