using Noqaro.Workbench.Documents;

namespace Noqaro.Workbench.Ports;

public sealed record StorageWritten(ContentFingerprint Fingerprint);
public sealed record StorageWriteConflict(string Message);
public union StorageWriteResult(StorageWritten, StorageWriteConflict);

public interface ISettingsWriteGuard
{
    bool HasUnsavedSettingsDocument();
}
