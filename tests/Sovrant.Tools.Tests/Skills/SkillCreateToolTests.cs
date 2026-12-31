using Sovrant.Tools.Skills;

namespace Sovrant.Tools.Tests.Skills;

// Saving goes through the skill service; see SkillServiceTests and the server's TeamSkillRoutesTests.
public sealed class SkillCreateToolTests
{
    [Fact]
    public void Definition_HasCorrectName() => Assert.Equal("SkillCreate", new SkillCreateTool(null!, null!).Definition.Name);
}
