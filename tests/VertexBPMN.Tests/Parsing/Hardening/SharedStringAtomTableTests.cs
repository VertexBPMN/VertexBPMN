using VertexBPMN.Engine.Performance;

namespace VertexBPMN.Tests.Parsing.Hardening;

[Collection("ProcessMemoryMeasurements")]
public sealed class SharedStringAtomTableTests
{
	[Fact]
	public void Concurrent_models_share_strings_without_retaining_unbounded_identifiers()
	{
		SharedStringAtomTable.ClearDynamicEntries();
		var vocabularySize = SharedStringAtomTable.Count;
		const string common = "userTask";
		var firstId = Guid.NewGuid().ToString("N");
		try
		{
			Assert.Same(firstId, SharedStringAtomTable.Intern(firstId));
			Parallel.For(0, 10_000, index =>
			{
				var id = $"process-id-{index}";
				Assert.Equal(id, SharedStringAtomTable.Intern(id));
			});
			Assert.Equal(vocabularySize + 4096, SharedStringAtomTable.Count);
			Assert.Same(firstId, SharedStringAtomTable.Intern(new string(firstId.AsSpan())));
			Assert.Same(common, SharedStringAtomTable.Intern(new string(common.AsSpan())));
		}
		finally
		{
			SharedStringAtomTable.ClearDynamicEntries();
		}
		Assert.Equal(vocabularySize, SharedStringAtomTable.Count);
	}
}
