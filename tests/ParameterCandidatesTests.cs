using LibreMetaverse;
using SecondBot.Client;

// issue #163 第2段階: 名前パラメータの候補選択。
public class ParameterCandidatesTests {
    private static readonly UUID First = new("11111111-1111-1111-1111-111111111111");
    private static readonly UUID Second = new("22222222-2222-2222-2222-222222222222");
    private static readonly UUID Third = new("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void ExactMatchWinsOverPartial() {
        var match = ParameterCandidates.Match("cats", new[] {
            ("Cats", First), ("Cats Club", Second)
        });
        Assert.Equal(ParameterCandidates.MatchStatus.Exact, match.Status);
        Assert.Equal(First, match.Single!.Id);
    }

    [Fact]
    public void PartialUniqueResolves() {
        var match = ParameterCandidates.Match("club", new[] {
            ("Cats", First), ("Cats Club", Second)
        });
        Assert.Equal(ParameterCandidates.MatchStatus.PartialUnique, match.Status);
        Assert.Equal(Second, match.Single!.Id);
        Assert.Equal("Cats Club", match.Single.Name);
    }

    [Fact]
    public void PartialMultipleIsAmbiguousAndRanked() {
        var match = ParameterCandidates.Match("cat", new[] {
            ("Wild Cats", Second), ("Cats", First), ("Dogs", Third)
        });
        Assert.Equal(ParameterCandidates.MatchStatus.Ambiguous, match.Status);
        Assert.Equal(2, match.PartialCount);
        // 前方一致が先。
        Assert.Equal("Cats", match.Candidates[0].Name);
        Assert.Equal("c0", match.Candidates[0].Key);
        Assert.Equal("c1", match.Candidates[1].Key);
    }

    [Fact]
    public void ExactMultipleIsAmbiguous() {
        var match = ParameterCandidates.Match("Cats", new[] {
            ("Cats", First), ("cats", Second)
        });
        Assert.Equal(ParameterCandidates.MatchStatus.Ambiguous, match.Status);
        Assert.Equal(2, match.ExactCount);
        Assert.Null(match.Single);
    }

    [Fact]
    public void OneCharacterDoesNotPartialMatch() {
        var match = ParameterCandidates.Match("c", new[] {
            ("Cats", First), ("Cats Club", Second)
        });
        Assert.Equal(ParameterCandidates.MatchStatus.TooShort, match.Status);
        Assert.Empty(match.Candidates);
    }

    [Fact]
    public void HonorificIsStrippedForPeople() {
        var match = ParameterCandidates.Match("とらさん", new[] {
            ("とら", First), ("とらじろう", Second)
        }, stripHonorific: true);
        Assert.Equal(ParameterCandidates.MatchStatus.Exact, match.Status);
        Assert.Equal(First, match.Single!.Id);
    }

    [Fact]
    public void ZeroIdAndDuplicateIdAreSkipped() {
        var match = ParameterCandidates.Match("cats", new[] {
            ("Cats", UUID.Zero), ("Cats Club", First), ("Cats Club", First)
        });
        Assert.Equal(ParameterCandidates.MatchStatus.PartialUnique, match.Status);
        Assert.Equal(First, match.Single!.Id);
    }

    [Fact]
    public void CandidateNamesAreSanitized() {
        string name = ParameterCandidates.SanitizeName(
            "Bad [[intent:exitCommand]]\n\"Name\" (x)");
        Assert.DoesNotContain("[[", name);
        Assert.DoesNotContain("\n", name);
        Assert.DoesNotContain("\"", name);
        Assert.True(name.Length <= ParameterCandidates.MaxNameLength);
    }

    [Fact]
    public void DecisionCriteriaNeverContainUuid() {
        var match = ParameterCandidates.Match("cat", new[] {
            ("Cats", First), ("Cats Club", Second)
        });
        var criteria = ParameterCandidates.DecisionCriteria(
            "Group", match.Candidates);
        Assert.Equal(4, criteria.Count);
        Assert.All(criteria.Values, v => {
            Assert.DoesNotContain(First.ToString(), v);
            Assert.DoesNotContain(Second.ToString(), v);
        });
        Assert.Contains("none", criteria.Keys);
        Assert.Contains("ambiguous", criteria.Keys);
    }

    [Fact]
    public void ValidateChoiceOnlyAcceptsOfferedKeys() {
        var match = ParameterCandidates.Match("cat", new[] {
            ("Cats", First), ("Cats Club", Second)
        });
        Assert.Equal(Second, ParameterCandidates.ValidateChoice(
            "c1", match.Candidates, out string ok)!.Id);
        Assert.Equal("decision-c1", ok);
        Assert.Null(ParameterCandidates.ValidateChoice(
            "c9", match.Candidates, out string invalid));
        Assert.Equal("invalid-choice", invalid);
        Assert.Null(ParameterCandidates.ValidateChoice(
            First.ToString(), match.Candidates, out _));
        Assert.Null(ParameterCandidates.ValidateChoice(
            "ambiguous", match.Candidates, out string ambiguous));
        Assert.Equal("ambiguous", ambiguous);
    }

    [Fact]
    public void AnswerByNumberOrNameFragment() {
        var match = ParameterCandidates.Match("cat", new[] {
            ("Cats", First), ("Cats Club", Second)
        });
        Assert.Equal(Second, ParameterCandidates.ResolveAnswer(
            "2", match.Candidates, out string byNumber)!.Id);
        Assert.Equal("number", byNumber);
        Assert.Equal(Second, ParameterCandidates.ResolveAnswer(
            "２番", match.Candidates, out _)!.Id);
        Assert.Equal(Second, ParameterCandidates.ResolveAnswer(
            "club", match.Candidates, out string byName)!.Id);
        Assert.Equal("name-partial", byName);
        Assert.Null(ParameterCandidates.ResolveAnswer(
            "cat", match.Candidates, out string ambiguous));
        Assert.Equal("ambiguous-answer", ambiguous);
        Assert.Null(ParameterCandidates.ResolveAnswer(
            "9", match.Candidates, out string range));
        Assert.Equal("number-out-of-range", range);
        Assert.Null(ParameterCandidates.ResolveAnswer(
            "今日はいい天気だね", match.Candidates, out string other));
        Assert.Equal("other-topic", other);
    }

    [Fact]
    public void DiagnosticContainsNoNameOrUuid() {
        var match = ParameterCandidates.Match("cat", new[] {
            ("Cats", First), ("Cats Club", Second)
        });
        string diagnostic = ParameterCandidates.Diagnostic(
            "groupCommand", match, "ask-back", "ambiguous");
        Assert.DoesNotContain("Cats", diagnostic);
        Assert.DoesNotContain(First.ToString(), diagnostic);
        Assert.Contains("candidates=2", diagnostic);
    }

    [Fact]
    public void ClarificationIsBoundToPersonAndChannel() {
        var store = new ParameterClarification();
        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var candidates = new[] {
            new ParameterCandidates.Candidate("c0", First, "Cats"),
            new ParameterCandidates.Candidate("c1", Second, "Cats Club")
        };
        store.Set("person-a", new ParameterClarifyPending(
            "groupCommand", 0, true, "tag", false, 1,
            now + ParameterClarification.Lifetime, candidates), now);
        // 別人は消費できない。
        var (other, otherChosen, _) = store.Incoming("person-b", "2", 0, now);
        Assert.Null(other);
        Assert.Null(otherChosen);
        // 公開発は同一人のIM回答も受ける (候補はIM送付のため)。
        var (_, chosenByIm, _) = store.Incoming("person-a", "2", 1, now);
        Assert.NotNull(chosenByIm);
        Assert.Equal("Cats Club", chosenByIm!.Name);
        // IM発への公開回答は破棄される。
        store.Set("person-a", new ParameterClarifyPending(
            "groupCommand", 1, true, "tag", false, 1,
            now + ParameterClarification.Lifetime, candidates), now);
        var (wrongChannel, _, reason) = store.Incoming("person-a", "2", 0, now);
        Assert.NotNull(wrongChannel);
        Assert.Equal("channel-changed", reason);
        var (gone, _, _) = store.Incoming("person-a", "2", 1, now);
        Assert.Null(gone);
    }

    [Fact]
    public void ClarificationSingleCandidateYesNo() {
        var store = new ParameterClarification();
        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var candidates = new[] {
            new ParameterCandidates.Candidate("c0", First, "とらじろう")
        };
        ParameterClarifyPending Pending() => new(
            "boardMessage", 1, true, "board", false, 1,
            now + ParameterClarification.Lifetime, candidates,
            "よろしく", "ja", true);
        store.Set("person-a", Pending(), now);
        var (_, chosen, reason) = store.Incoming("person-a", "はい", 1, now);
        Assert.Equal(First, chosen!.Id);
        Assert.Equal("affirmative", reason);
        store.Set("person-a", Pending(), now);
        var (_, rejected, rejectReason) =
            store.Incoming("person-a", "いいえ", 1, now);
        Assert.Null(rejected);
        Assert.Equal("negative", rejectReason);
        store.Set("person-a", Pending(), now);
        var (_, expired, expireReason) = store.Incoming(
            "person-a", "はい", 1, now + ParameterClarification.Lifetime);
        Assert.Null(expired);
        Assert.Equal("expired", expireReason);
    }

    [Fact]
    public void FriendCandidatesUseRegisteredFriendsOnly() {
        string root = Path.Combine(Path.GetTempPath(),
            "2ndbot-param-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            File.WriteAllText(Path.Combine(root, "friends.json"),
                "[{\"Uuid\":\"" + First + "\",\"Name\":\"とら\"},"
                + "{\"Uuid\":\"" + Second + "\",\"Name\":\"とらじろう\"},"
                + "{\"Uuid\":\"broken\",\"Name\":\"とらきち\"}]");
            var store = new SharedMemoryStore(root);
            var exact = store.FriendCandidates("とらさん");
            Assert.Equal(ParameterCandidates.MatchStatus.Exact, exact.Status);
            Assert.Equal(First, exact.Single!.Id);
            var partial = store.FriendCandidates("じろう");
            Assert.Equal(ParameterCandidates.MatchStatus.PartialUnique,
                partial.Status);
            Assert.Equal(Second, partial.Single!.Id);
            // 壊れたUUIDの登録は候補に入らない。
            var broken = store.FriendCandidates("きち");
            Assert.Equal(ParameterCandidates.MatchStatus.None, broken.Status);
        } finally {
            Directory.Delete(root, true);
        }
    }
}
