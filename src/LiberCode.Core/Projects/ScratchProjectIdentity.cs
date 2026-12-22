namespace LiberCode.Core.Projects;

/// <summary>The reserved local checkout identity used by project-free conversations.</summary>
public static class ScratchProjectIdentity
{
    public const string Id = "libercode-local-scratch";

    public static string PaletteProjectTerm(string projectId, string projectName) =>
        projectId == Id ? "" : projectName;
}
