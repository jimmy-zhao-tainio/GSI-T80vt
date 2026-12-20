using System.Text;

namespace T80.Vi;

internal sealed partial class ViDesk
{
    private readonly List<string> commandHistory = [], searchHistory = [];
    private (string Draft, int Caret, int Index)? browsing;
    private int promptCaret; // UTF-16 offset, including the protected prompt character.

    private void BeginPrompt(string leader)
    {
        completion = null;
        runtimeNames = null;
        prompt = leader;
        promptCaret = 1;
        browsing = null;
    }

    private List<string> History(char leader) => leader == ':' ? commandHistory : searchHistory;

    private void Recall(string text, int direction)
    {
        var history = History(text[0]);
        var (draft, caret, index) = browsing ?? (text, promptCaret, history.Count);
        var filter = draft.AsSpan(1, caret - 1);
        for (int i = index + direction; i >= 0 && i < history.Count; i += direction)
        {
            if (!history[i].AsSpan().StartsWith(filter, StringComparison.Ordinal)) continue;
            browsing = (draft, caret, i);
            prompt = text[0] + history[i];
            promptCaret = prompt.Length;
            return;
        }
        if (direction > 0)
        {
            prompt = draft;
            promptCaret = caret;
            browsing = null;
        }
    }

    private void SubmitPrompt(string text)
    {
        prompt = null;
        completion = null;
        string value = text[1..];
        if (historyWindow == null) RememberHistory(text[0], value);

        // Repeat and macros need the accepted text. Replaying an Up key
        // could select a different command after the history has changed.
        void Record(string token)
        {
            command.Add(token);
            if (recorder != 0 && playbackDepth == 0) recording.Add(token);
        }
        if (value.Length != 0) Record("\0" + value);
        Record("<CR>");

        if (text[0] == ':') Ex(value);
        else Search(value, text[0] == '?', Count);
        if (!insert) EndCommand();
    }

    private static int Before(string text, int at, int floor = 1) =>
        at <= floor ? floor : at - (at - floor >= 2 && char.IsSurrogatePair(text, at - 2) ? 2 : 1);

    private static int After(string text, int at) =>
        at == text.Length ? at : at + (char.IsSurrogatePair(text, at) ? 2 : 1);

    private static int PromptWord(string text, int at)
    {
        // Skip spaces, then remove a run of word characters or punctuation.
        bool Word(int index) => text[index] == '_' ||
            Rune.TryGetRuneAt(text, index, out var glyph) && Rune.IsLetterOrDigit(glyph);
        while (at > 1 && char.IsWhiteSpace(text[at - 1])) at--;
        if (at == 1) return at;
        at = Before(text, at);
        bool word = Word(at);
        while (at > 1 && !char.IsWhiteSpace(text[at - 1]) && Word(Before(text, at)) == word)
            at = Before(text, at);
        return at;
    }

    private void PromptKey(string text, string token)
    {
        if (explorer != null && token != "<Esc>")
        {
            Explore(token);
            return;
        }
        if (text[0] == ':' && token is "<Tab>" or "<S-Tab>")
        {
            CompletePrompt(text, token == "<S-Tab>");
            return;
        }
        if (token == "<C-e>" && completion is { Current: >= 0 } active)
        {
            prompt = active.Original;
            promptCaret = active.Caret;
            completion = null;
            return;
        }
        completion = null;
        if (token is "<Up>" or "<Down>")
        {
            Recall(text, token == "<Up>" ? -1 : 1);
            return;
        }

        browsing = null;
        int start = promptCaret, end = promptCaret;
        string value = "";
        switch (token)
        {
            case "<CR>": SubmitPrompt(text); return;
            case "<Esc>":
            case "<BS>" when text.Length == 1:
                if (recorder != 0 && playbackDepth == 0) recording.Add("<Esc>");
                Normal();
                return;
            case "<Home>": promptCaret = 1; return;
            case "<End>": promptCaret = text.Length; return;
            case "<Left>": promptCaret = Before(text, start); return;
            case "<Right>": promptCaret = After(text, end); return;
            case "<Del>": end = After(text, end); break;
            case "<BS>": start = Before(text, start); break;
            case "<C-u>": start = 1; break;
            case "<C-w>": start = PromptWord(text, start); break;
            default:
                if (token[0] == '\0') value = token[1..].Replace("\n", "");
                else if (token.Length == 1) value = token;
                else return;
                break;
        }
        prompt = string.Concat(text.AsSpan(0, start), value, text.AsSpan(end));
        promptCaret = start + value.Length;
        if (char.IsSurrogatePair(prompt, promptCaret - 1)) promptCaret++;
        if (prompt[0] == ':' && playbackDepth == 0) completion = Suggestions(prompt, false);
    }
}
