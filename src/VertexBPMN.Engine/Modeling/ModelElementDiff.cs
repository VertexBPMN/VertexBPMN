using System.Xml.Linq;

namespace VertexBPMN.Engine.Modeling;

public sealed record ModelElementDiff(IReadOnlyList<string> Added, IReadOnlyList<string> Removed, IReadOnlyList<string> Changed)
{
	internal static ModelElementDiff Compare(XDocument before, XDocument after)
	{
		var original = Elements(before);
		var updated = Elements(after);
		var added = updated.Keys.Except(original.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
		var removed = original.Keys.Except(updated.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
		var changed = original.Keys.Intersect(updated.Keys, StringComparer.Ordinal)
			.Where(id => ParentId(original[id]) != ParentId(updated[id]) || !XNode.DeepEquals(OwnContent(original[id]), OwnContent(updated[id])))
			.Order(StringComparer.Ordinal).ToArray();
		return new(added, removed, changed);
	}

	private static Dictionary<string, XElement> Elements(XDocument document) =>
		document.Descendants().Where(e => e.Attribute("id") is not null).ToDictionary(e => (string)e.Attribute("id")!, StringComparer.Ordinal);

	private static string? ParentId(XElement element) =>
		(string?)element.Ancestors().FirstOrDefault(parent => parent.Attribute("id") is not null)?.Attribute("id");

	// Each identified descendant has its own entry. Compare unlabelled content as part of its nearest owner.
	private static XElement OwnContent(XElement element) =>
		new(element.Name, element.Attributes(), element.Nodes().Where(node => node is not XElement child || child.Attribute("id") is null)
			.Select(node => node is XElement child ? OwnContent(child) : node));
}
