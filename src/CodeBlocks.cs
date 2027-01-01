using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Stickies_Window
{
    // Code blocks.
    //   ```  then Enter (or Space)   -> a code block starts on that line
    //   Ctrl+Shift+K                 -> turns the selected lines (or the line you are on) into a code block, and back
    // Inside a block: Enter keeps the indent. Leave it with ``` + Enter on its own line, or Enter on two empty lines.
    // A block is Consolas text on a dark background, with syntax colors that fit most languages (one set of rules
    // for comments, strings, numbers, keywords and function names: there is no language to pick).
    // The dark background is the text box's own per-character background and nothing is painted over it, so a block
    // can't drift or flicker. Its right edge follows the text of each line.
    partial class NoteForm
    {
        static readonly Color CodeBackColor = Color.FromArgb(0x1C, 0x1D, 0x21);
        Color CodeBack { get { return CodeBackColor; } }

        // any dark background marks a code block (highlights are always light colors)
        static bool IsCodeBackRef(int colorref)
        {
            Color c = ColorTranslator.FromWin32(colorref);
            return Palette.Luminance(c) < 0.06;
        }

        static readonly Color CodeText = Color.FromArgb(0xE3, 0xE5, 0xE8);
        static readonly Color CKeyword = Color.FromArgb(0xC6, 0x78, 0xDD);
        static readonly Color CString = Color.FromArgb(0x98, 0xC3, 0x79);
        static readonly Color CComment = Color.FromArgb(0x7F, 0x84, 0x8E);
        static readonly Color CNumber = Color.FromArgb(0xD1, 0x9A, 0x66);
        static readonly Color CFunction = Color.FromArgb(0x61, 0xAF, 0xEF);
        static readonly Color CType = Color.FromArgb(0xE5, 0xC0, 0x7B);
        static readonly Color CProperty = Color.FromArgb(0xE0, 0x6C, 0x75);
        const string CodeFont = "Consolas";
        static int CodePad { get { return 0; } }

        Timer codeTimer;
        bool codeBusy;

        // ---------- is this line inside a code block? ----------
        bool IsCodeLine(int lineStart)
        {
            int n = text.TextLength;
            if (lineStart < n) text.Select(lineStart, 1); else text.Select(n, 0);
            CHARFORMAT2 cf = GetCf(text);
            return (cf.dwMask & CFM_BACKCOLOR) != 0 && (cf.dwEffects & CFE_AUTOBACKCOLOR) == 0
                   && IsCodeBackRef(cf.crBackColor);
        }

        bool IsCodeLineKeepView(int lineStart)
        {
            int ss, sl;
            Point view = SaveView(out ss, out sl);
            try { return IsCodeLine(lineStart); }
            finally { RestoreView(view, ss, sl); }
        }

        void CodeFormat(int start, int length, Color color, bool italic)
        {
            text.Select(start, length);
            SetFace(text, CodeFont);
            SetBack(text, CodeBack);
            SetTextColor(text, color);
            SetEffect(text, CFM_ITALIC, italic);
            SetEffect(text, CFM_BOLD, false);
            SetEffect(text, CFM_UNDERLINE, false);
            SetEffect(text, CFM_STRIKEOUT, false);
            text.SelectionIndent = CodePad;
            text.SelectionRightIndent = CodePad;
            text.SelectionAlignment = HorizontalAlignment.Left;
        }

        void NormalFormat(int start, int length)
        {
            text.Select(start, length);
            SetFace(text, text.Font.Name);
            ClearBack(text);
            SetTextColor(text, DefaultText);
            SetEffect(text, CFM_ITALIC, false);
        }

        // ---------- Enter / Space ----------
        // Returns true if the key was used for a code block
        public bool HandleCodeKey(Keys k)
        {
            if (text.SelectionLength != 0) return false;
            string t = text.Text;
            int caret = Math.Min(text.SelectionStart, t.Length);
            int ls = caret == 0 ? 0 : t.LastIndexOf('\n', caret - 1) + 1;
            int le = t.IndexOf('\n', caret);
            if (le < 0) le = t.Length;
            string before = t.Substring(ls, caret - ls);
            string line = t.Substring(ls, le - ls);

            Match start = Regex.Match(before, @"^\s*```([A-Za-z0-9+#._-]*)\s*$");
            if (k == Keys.Space && !start.Success) return false;     // typing spaces stays fast

            bool inCode = IsCodeLineKeepView(ls);
            if (!(start.Success && caret == le && !inCode) && (k != Keys.Return || !inCode)) return false;
            try
            {
                codeBusy = true;
                if (start.Success && caret == le && !inCode)
                {
                    StartCodeBlock(ls, caret);
                    return true;
                }

                // ``` alone on a line inside a block: the block ends here
                if (line.Trim() == "```")
                {
                    ReplaceStyled(ls, le - ls + (le < t.Length ? 1 : 0), "\n", false, ls);
                    return true;
                }

                // Enter on an empty line just after another empty code line: leave the block
                // (lines holding only the indent count as empty)
                if (line.Trim().Length == 0 && ls > 0)
                {
                    int pe = ls - 1;                                   // the line break ending the previous line
                    int ps = pe == 0 ? 0 : t.LastIndexOf('\n', pe - 1) + 1;
                    if (t.Substring(ps, pe - ps).Trim().Length == 0 && IsCodeLineKeepView(ps))
                    {
                        ReplaceStyled(ps, le - ps + (le < t.Length ? 1 : 0), "\n", false, ps);
                        return true;
                    }
                }

                // a new code line that keeps this line's indent
                int ind = 0;
                while (ind < before.Length && (before[ind] == ' ' || before[ind] == '\t')) ind++;
                text.SelectedText = "\n" + before.Substring(0, ind);
                return true;
            }
            finally
            {
                codeBusy = false;
                ScheduleCode();
            }
        }

        // The ``` line becomes an empty code line, in ONE edit (one Undo step)
        void StartCodeBlock(int ls, int caret)
        {
            int len = caret - ls + (caret < text.TextLength ? 1 : 0);      // the line and its line break
            ReplaceStyled(ls, len, "\n", true, ls);
        }

        // Puts s in place of [start, start+length) as one edit, so a single Undo takes it back.
        // code: the code-block look (the first labelLen characters get the gray label color); otherwise normal text.
        void ReplaceStyled(int start, int length, string s, bool code, int caretAfter)
        {
            Font f = text.SelectionFont ?? text.Font;
            using (var tmp = new RichTextBox())
            {
                tmp.Font = code ? f : text.Font;
                tmp.ForeColor = DefaultText;
                tmp.Text = s;
                tmp.SelectAll();
                if (code)
                {
                    SetFace(tmp, CodeFont);
                    SetBack(tmp, CodeBack);
                    SetTextColor(tmp, CodeText);
                    SetEffect(tmp, CFM_ITALIC, false);
                    tmp.SelectionIndent = CodePad;
                    tmp.SelectionRightIndent = CodePad;
                }
                else
                {
                    SetFace(tmp, text.Font.Name);
                    ClearBack(tmp);
                    SetTextColor(tmp, DefaultText);
                    tmp.SelectionIndent = 0;
                    tmp.SelectionRightIndent = 0;
                    tmp.SelectionAlignment = HorizontalAlignment.Left;
                }
                string rtf = StripFinalPar(tmp.Rtf);
                text.Select(start, Math.Max(0, Math.Min(length, text.TextLength - start)));
                text.SelectedRtf = rtf;
            }
            text.Select(Math.Min(caretAfter, text.TextLength), 0);
        }

        // Ctrl+Shift+K: the selected lines (or the line the caret is on) become a code block. If they already are
        // a code block, they go back to normal text.
        void ToggleCodeBlock()
        {
            if (text.Composing) return;
            int a, b;
            LinesRange(out a, out b);
            string t = text.Text;
            bool allCode = text.TextLength > 0;
            int pos = a;
            while (allCode)
            {
                if (!IsCodeLineKeepView(pos)) allCode = false;
                int nl = t.IndexOf('\n', pos);
                if (nl < 0 || nl >= b) break;
                pos = nl + 1;
            }

            string body = StripPadding(t.Substring(a, b - a));
            try
            {
                codeBusy = true;
                if (allCode) ReplaceStyled(a, b - a, body, false, a + body.Length);
                else if (body.Length == 0) ReplaceStyled(a, 0, "\n", true, a);          // an empty line: a fresh code line
                else ReplaceStyled(a, b - a, body, true, a + body.Length);
            }
            finally
            {
                codeBusy = false;
                ScheduleCode();
            }
        }

        // ---------- syntax colors (a moment after you stop typing) ----------
        void ScheduleCode()
        {
            if (codeBusy) return;
            if (text.Composing) return;                 // never while a Chinese word is being typed
            if (codeTimer == null)
            {
                codeTimer = new Timer();
                codeTimer.Interval = 350;
                codeTimer.Tick += (s, e) =>
                {
                    codeTimer.Stop();
                    if (text.Composing) { codeTimer.Start(); return; }
                    RunCodePass();
                };
            }
            codeTimer.Stop();
            codeTimer.Start();
        }

        // Only while typing inside a code block (checked without moving anything)
        bool CaretInCode()
        {
            CHARFORMAT2 cf = GetCf(text);
            return (cf.dwMask & CFM_BACKCOLOR) != 0 && (cf.dwEffects & CFE_AUTOBACKCOLOR) == 0
                   && IsCodeBackRef(cf.crBackColor);
        }

        void HighlightBlockAtCaret()
        {
            if (codeBusy || IsDisposed || text.TextLength == 0 || !text.IsHandleCreated) return;
            if (!CaretInCode()) return;
            int ss, sl;
            Point view = SaveView(out ss, out sl);
            codeBusy = true;
            TomUndo(TomSuspend);
            try
            {
                string t = text.Text;
                var starts = new List<int>();
                starts.Add(0);
                for (int i = 0; i < t.Length; i++) if (t[i] == '\n') starts.Add(i + 1);
                int ci = 0;
                for (int i = 0; i < starts.Count; i++) if (starts[i] <= ss) ci = i;
                if (!IsCodeLine(starts[ci])) return;

                int a = ci, b = ci;
                while (a > 0 && IsCodeLine(starts[a - 1])) a--;
                while (b + 1 < starts.Count && IsCodeLine(starts[b + 1])) b++;

                int blockStart = starts[a];
                int blockEnd = b + 1 < starts.Count ? starts[b + 1] - 1 : t.Length;
                if (blockEnd > blockStart)
                {
                    string body = t.Substring(blockStart, blockEnd - blockStart);
                    CodeFormat(blockStart, blockEnd - blockStart, CodeText, false);
                    foreach (var tok in Tokenize(body))
                    {
                        text.Select(blockStart + tok.Start, tok.Length);
                        SetTextColor(text, tok.Color);
                    }
                }
            }
            catch (Exception ex) { Log.Write("code block: " + ex.Message); }
            finally
            {
                TomUndo(TomResume);
                codeBusy = false;
                RestoreView(view, ss, sl);
            }
        }

        // ---------- syntax colors: one set of rules that fits most languages ----------
        class Tok { public int Start, Length; public Color Color; }

        static HashSet<string> Set(string words)
        {
            return new HashSet<string>(words.Split(' '), StringComparer.Ordinal);
        }

        // keywords from many languages together
        static readonly HashSet<string> Words = Set("and as assert async await break case catch class const continue def default del delete do " +
            "elif else elsif end enum except export extends extern False false final finally fn for foreach from func function global goto if impl " +
            "implements import in include inline instanceof interface internal is lambda let local namespace native new nil None nonlocal not null " +
            "nullptr of operator or out override package pass private protected pub public raise readonly ref return self static struct super switch " +
            "template then this throw throws True true try typedef typeof undefined union unless unsigned until use using var virtual void volatile " +
            "while with yield mut match trait crate loop fi done esac sizeof abstract bool boolean byte char decimal double float int integer long " +
            "short signed string number any auto typename");

        // SQL words only count when written in capitals
        static readonly HashSet<string> SqlWords = Set("select from where insert into values update set delete create table drop alter join left " +
            "right inner outer on group by order having limit as and or not null is in like distinct count sum avg min max primary key foreign " +
            "references union all exists between case when then else end");

        static readonly Regex Universal = new Regex(
            // comments: // ...   /* ... */   <!-- ... -->   -- ...
            @"(?<c>//[^\n]*|/\*[\s\S]*?(\*/|$)|<!--[\s\S]*?(-->|$)|(?<![^\s])--(?=\s|$)[^\n]*)" +
            // JSON and CSS style keys, like "name":
            @"|(?<a>""(\\.|[^""\\\n])*""(?=\s*:))" +
            // strings: triple quoted, double quoted, single quoted, backtick
            @"|(?<s>""""""[\s\S]*?(""""""|$)|'''[\s\S]*?('''|$)|""(\\.|[^""\\\n])*""?|'(\\.|[^'\\\n])*'?|`(\\.|[^`\\])*`?)" +
            // C style preprocessor lines
            @"|(?<p>^[ \t]*#(include|define|undef|if|ifdef|ifndef|else|elif|endif|pragma|region|endregion|error|warning|line)\b)" +
            // the <file> after #include
            @"|(?<s>(?<=^[ \t]*#include[ \t]*)<[^>\n]*>)" +
            // numbers and #rrggbb colors
            @"|(?<n>\b0[xX][0-9a-fA-F_]+\b|\b\d[\d_]*(\.\d+)?([eE][+-]?\d+)?\b|#[0-9a-fA-F]{3,8}\b)" +
            // # comments (python, shell, ruby, yaml), only where a comment can start
            @"|(?<c>(?<![^\s;])#[^\n]*)" +
            // html tags
            @"|(?<t>(?<![\w)\]])</?[A-Za-z][A-Za-z0-9-]*)" +
            @"|(?<w>\b[A-Za-z_$][A-Za-z0-9_$]*\b)",
            RegexOptions.Multiline);

        static List<Tok> Tokenize(string code)
        {
            var list = new List<Tok>();
            foreach (Match m in Universal.Matches(code))
            {
                if (m.Length == 0) continue;
                Color? c = null;
                if (m.Groups["c"].Success) c = CComment;
                else if (m.Groups["s"].Success) c = CString;
                else if (m.Groups["n"].Success) c = CNumber;
                else if (m.Groups["p"].Success) c = CKeyword;
                else if (m.Groups["t"].Success || m.Groups["a"].Success) c = CProperty;
                else if (m.Groups["w"].Success)
                {
                    string w = m.Value;
                    bool caps = w.Length > 1 && w == w.ToUpperInvariant();
                    if (Words.Contains(w) || (caps && SqlWords.Contains(w.ToLowerInvariant()))) c = CKeyword;
                    else
                    {
                        int after = m.Index + m.Length;
                        while (after < code.Length && (code[after] == ' ' || code[after] == '\t')) after++;
                        if (after < code.Length && code[after] == '(') c = CFunction;
                        else if (char.IsUpper(w[0]) && w.Length > 1 && !caps) c = CType;
                    }
                }
                if (c.HasValue) list.Add(new Tok { Start = m.Index, Length = m.Length, Color = c.Value });
            }
            return list;
        }

        // ---------- keeping our coloring out of Undo (Text Object Model, where available) ----------
        const int EM_GETOLEINTERFACE = 0x43C, TomSuspend = -9999995, TomResume = -9999994;
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, out IntPtr l);
        object tomDoc;
        bool tomFailed;

        void TomUndo(int what)
        {
            if (tomFailed) return;
            try
            {
                if (tomDoc == null)
                {
                    IntPtr p;
                    SendMessage(text.Handle, EM_GETOLEINTERFACE, IntPtr.Zero, out p);
                    if (p == IntPtr.Zero) { tomFailed = true; return; }
                    tomDoc = Marshal.GetObjectForIUnknown(p);
                    Marshal.Release(p);
                }
                tomDoc.GetType().InvokeMember("Undo", BindingFlags.InvokeMethod, null, tomDoc, new object[] { what });
            }
            catch { tomFailed = true; }
        }
    }
}
