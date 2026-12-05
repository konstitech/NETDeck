namespace konstitech.DotNetDeck.Application.Features.Workspace;

public enum ExplorerError
{
    None, WorkspaceUnavailable, NoSolutions, WorkspaceLimitExceeded, InvalidSolution,
    NoProjects, InvalidProject, MetadataUnsupported, PathOutsideWorkspace, UnsafePath,
    DirectoryUnavailable, FileUnavailable, UnsupportedProject, OutsideProject,
    InvalidTypeKind, InvalidTypeName, InvalidNamespace, DestinationExists, WriteDenied,
    WriteFailed, WriteCleanupFailed, InvalidLine, EditorNotFound, EditorLaunchFailed,
    EditorNonZeroExit, EditorTimedOut, Cancelled
}
