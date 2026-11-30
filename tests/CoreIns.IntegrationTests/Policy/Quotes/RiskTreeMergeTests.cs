using System.Text.Json.Nodes;
using CoreIns.Modules.Policy.Domain;

namespace CoreIns.IntegrationTests.Policy.Quotes;

/// <summary>BO-POL-04: the pure field-level diff and three-way merge of risk trees (no database).</summary>
public sealed class RiskTreeMergeTests
{
    private static JsonObject Tree(int capacity = 1400, string use = "PRIVATE", bool second = false, string driverLicensed = "2010")
    {
        var vehicles = new JsonArray(new JsonObject { ["locator"] = "V1", ["plate"] = "IKX1234", ["engineCapacityCc"] = capacity, ["use"] = use });
        if (second)
        {
            vehicles.Add(new JsonObject { ["locator"] = "V2", ["plate"] = "ABC9999", ["engineCapacityCc"] = 1000 });
        }

        return new JsonObject
        {
            ["vehicles"] = vehicles,
            ["drivers"] = new JsonArray(new JsonObject { ["locator"] = "D1", ["partyId"] = "P1", ["yearFirstLicensed"] = driverLicensed }),
            ["coverages"] = new JsonArray(new JsonObject { ["coverageCode"] = "MTPL", ["elementLocator"] = "V1", ["selected"] = true }),
            ["questionSets"] = new JsonArray(),
        };
    }

    [Fact]
    public void Diff_lists_changed_added_and_removed_and_is_symmetric()
    {
        var a = Tree(1400, second: false);
        var b = Tree(1600, "BUSINESS", second: true);

        var forward = RiskTreeJson.Diff(a, b);
        var backward = RiskTreeJson.Diff(b, a);

        forward.Select(c => c.Path).ShouldBe(["vehicles[V1].engineCapacityCc", "vehicles[V1].use", "vehicles[V2]"]);
        forward.Single(c => c.Path == "vehicles[V2]").Change.ShouldBe("ADDED");
        backward.Select(c => c.Path).ShouldBe(forward.Select(c => c.Path));
        backward.Single(c => c.Path == "vehicles[V2]").Change.ShouldBe("REMOVED");
        foreach (var f in forward.Where(c => c.Field is not null))
        {
            var mirror = backward.Single(c => c.Path == f.Path);
            (mirror.Before, mirror.After).ShouldBe((f.After, f.Before));
        }

        RiskTreeJson.Diff(a, Tree(1400)).ShouldBeEmpty();
    }

    [Fact]
    public void Merge_applies_your_change_silently_takes_theirs_and_conflicts_only_on_the_same_field()
    {
        var original = Tree();
        var mine = Tree(capacity: 1600);
        var theirs = Tree(driverLicensed: "2012");

        var merged = RiskTreeJson.Merge(original, mine, theirs);

        merged.Conflicts.ShouldBeEmpty();
        merged.Applied.ShouldBe(1);
        merged.Tree["vehicles"]![0]!["engineCapacityCc"]!.GetValue<int>().ShouldBe(1600);
        merged.Tree["drivers"]![0]!["yearFirstLicensed"]!.GetValue<string>().ShouldBe("2012");

        var clash = RiskTreeJson.Merge(original, mine, Tree(capacity: 1800));
        var conflict = clash.Conflicts.Single();
        (conflict.Kind, conflict.Field, conflict.Original, conflict.Yours, conflict.Theirs).ShouldBe(("FIELD_CHANGED", "engineCapacityCc", "1400", "1600", "1800"));
        clash.Tree["vehicles"]![0]!["engineCapacityCc"]!.GetValue<int>().ShouldBe(1800);

        // Accepting yours puts your value in; discarding needs no change.
        RiskTreeJson.AcceptYours(clash.Tree, "vehicles", "V1", "engineCapacityCc", "FIELD_CHANGED", "1600");
        clash.Tree["vehicles"]![0]!["engineCapacityCc"]!.GetValue<int>().ShouldBe(1600);
    }

    [Fact]
    public void Merge_never_drops_an_element_the_other_side_removed_when_you_changed_it()
    {
        var original = Tree(second: true);
        var mine = Tree(second: true);
        mine["vehicles"]![1]!["use"] = "BUSINESS";
        var theirs = Tree(second: false); // V2 removed by the other transaction

        var merged = RiskTreeJson.Merge(original, mine, theirs);

        var conflict = merged.Conflicts.Single();
        (conflict.Kind, conflict.ElementKey).ShouldBe(("ELEMENT_REMOVED_BY_OTHER", "V2"));
        merged.Tree["vehicles"]!.AsArray().Count.ShouldBe(1);
        RiskTreeJson.AcceptYours(merged.Tree, "vehicles", "V2", null, conflict.Kind, conflict.Yours);
        merged.Tree["vehicles"]!.AsArray().Count.ShouldBe(2);

        // An element the other side removed and you left alone is simply removed (no conflict).
        RiskTreeJson.Merge(original, Tree(second: true), theirs).Conflicts.ShouldBeEmpty();

        // You removed it while they changed it: conflict, and their version stays until decided.
        var theirsChanged = Tree(second: true);
        theirsChanged["vehicles"]![1]!["use"] = "TAXI";
        var removedByYou = RiskTreeJson.Merge(original, Tree(second: false), theirsChanged);
        removedByYou.Conflicts.Single().Kind.ShouldBe("ELEMENT_REMOVED_BY_YOU");
        removedByYou.Tree["vehicles"]!.AsArray().Count.ShouldBe(2);
    }
}
