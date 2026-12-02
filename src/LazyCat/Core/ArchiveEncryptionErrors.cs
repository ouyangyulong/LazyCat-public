namespace LazyCat.Core;

// Keep missing credentials and unverified encrypted payload failures out of archive damage tracking.
public sealed class ArchiveEncryptedException() : NotSupportedException("文件已加密。");
public sealed class ArchiveDecryptionException(Exception inner) : NotSupportedException("文件读取失败。", inner);
