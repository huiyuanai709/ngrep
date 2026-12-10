namespace Ngrep.Search;

/// <summary>
/// Byte meta-engine for one ASCII pattern, in the shape of ripgrep's
/// <c>regex_automata::meta::Regex</c>. An exact literal or a small literal
/// alternation is the match (SIMD / Teddy). Otherwise a required-literal
/// prefilter with no false negatives narrows the haystack, and a lazy byte DFA
/// reports match spans. The Pike VM is the fallback when the DFA cannot be built
/// (<c>\Z</c>, or a state cap). Backreferences and lookaround never reach here.
/// </summary>
internal sealed class MetaRegex
{
    private readonly ByteProgram? _fast;
    private readonly LazyDfa? _dfa;
    private readonly PikeProgram? _pike;
    private readonly LiteralQuery? _literals;
    private readonly bool _ignoreCase;
    private readonly bool _lineWindow;

    private MetaRegex(ByteProgram? fast, LazyDfa? dfa, PikeProgram? pike, LiteralQuery? literals, bool ignoreCase, bool lineWindow)
    {
        _fast = fast;
        _dfa = dfa;
        _pike = pike;
        _literals = literals;
        _ignoreCase = ignoreCase;
        _lineWindow = lineWindow;
    }

    public static MetaRegex Wrap(ByteProgram program, string pattern, bool ignoreCase)
    {
        ByteProgram? fast = program is LiteralProgram or LiteralAltProgram or ClassRunProgram or SequenceProgram
            ? program
            : null;
        PikeProgram? pike = null;
        LazyDfa? dfa = null;
        if (fast == null)
        {
            pike = program switch
            {
                PikeProgram direct => direct,
                DfaProgram wrapped => wrapped.Pike,
                _ => null,
            };
            if (pike != null && LazyDfa.TryCreate(pike, out var built))
            {
                dfa = built;
            }
        }

        var literals = LiteralQuery.FromPatterns([pattern], regex: true);
        var lineWindow = dfa != null
            && literals is { HasLinePrefilter: true }
            && pike != null
            && !CanCrossLine(pike)
            && !HasAbsoluteAnchor(pike);
        return new MetaRegex(fast, dfa, pike, literals, ignoreCase, lineWindow);
    }

    public void Collect(ReadOnlySpan<byte> text, bool allowNewline, bool stopAtFirst, List<ByteMatch> hits)
    {
        if (_fast != null)
        {
            _fast.Collect(text, allowNewline, stopAtFirst, hits);
            return;
        }

        if (_dfa == null)
        {
            _pike?.Collect(text, allowNewline, stopAtFirst, hits);
            return;
        }

        if (_lineWindow)
        {
            CollectLines(text, allowNewline, stopAtFirst, hits);
            return;
        }

        if (_literals != null && _literals.Misses(text, _ignoreCase))
        {
            return;
        }

        _dfa.Collect(text, allowNewline, stopAtFirst, hits);
    }

    private void CollectLines(ReadOnlySpan<byte> text, bool allowNewline, bool stopAtFirst, List<ByteMatch> hits)
    {
        var starts = new List<int>();
        if (!_literals!.CandidateLineStarts(text, _ignoreCase, starts))
        {
            if (!_literals.Misses(text, _ignoreCase))
            {
                _dfa!.Collect(text, allowNewline, stopAtFirst, hits);
            }

            return;
        }

        var local = new List<ByteMatch>(4);
        foreach (var lineStart in starts)
        {
            var newline = text[lineStart..].IndexOf((byte)'\n');
            var end = newline < 0 ? text.Length : lineStart + newline;
            local.Clear();
            _dfa!.Collect(text[lineStart..end], allowNewline, stopAtFirst, local);
            foreach (var hit in local)
            {
                hits.Add(new ByteMatch(hit.Index + lineStart, hit.Length));
                if (stopAtFirst)
                {
                    return;
                }
            }
        }
    }

    private static bool CanCrossLine(PikeProgram pike)
    {
        foreach (var inst in pike.Instructions)
        {
            if (inst.Op == PikeProgram.Op.Class && ByteAutomaton.MaskHas(inst.M0, inst.M1, inst.M2, inst.M3, (byte)'\n'))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAbsoluteAnchor(PikeProgram pike)
    {
        foreach (var inst in pike.Instructions)
        {
            if (inst.Op is PikeProgram.Op.Bos or PikeProgram.Op.Eos or PikeProgram.Op.Eow)
            {
                return true;
            }
        }

        return false;
    }
}
