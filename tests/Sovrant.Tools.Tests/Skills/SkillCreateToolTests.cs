using Sovrant.Tools.Skills;

namespace Sovrant.Tools.Tests.Skills;

/// <summary>
/// For tests that change the current folder. The whole test process shares it, so they must not run beside tests that
/// start programs: those then start in a folder that is about to be deleted.
/// </summary>
[CollectionDefinition(nameof(ChangesCurrentDirectory), DisableParallelization = true)]
public sealed class ChangesCurrentDirectory;

// Saving goes through the skill service; see SkillServiceTests and the server's TeamSkillRoutesTests.
public sealed class SkillCreateToolTests
{
    [Fact]
    public void Definition_HasCorrectName() => Assert.Equal("SkillCreate", new SkillCreateTool(null!, null!).Definition.Name);
}
