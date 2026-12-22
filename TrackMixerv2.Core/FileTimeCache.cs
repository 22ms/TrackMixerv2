namespace TrackMixerv2;

public static class FileTimeCache
{
    private static readonly Dictionary<string, DateTime> CreationTimes = new(StringComparer.OrdinalIgnoreCase);

    public static DateTime GetCreationTime(string path)
    {
        lock (CreationTimes)
        {
            if (CreationTimes.TryGetValue(path, out DateTime cached))
                return cached;

            DateTime creationTime = File.GetCreationTime(path);
            DateTime writeTime = File.GetLastWriteTime(path);
            // Copying a clip to another drive resets CreationTime to the copy date while LastWriteTime stays intact.
            DateTime effective = writeTime < creationTime ? writeTime : creationTime;
            CreationTimes[path] = effective;
            return effective;
        }
    }

    public static DateTime Record(string path, DateTime creationTime, DateTime writeTime)
    {
        DateTime effective = writeTime < creationTime ? writeTime : creationTime;
        lock (CreationTimes)
            CreationTimes[path] = effective;
        return effective;
    }

    public static void Remove(string path)
    {
        lock (CreationTimes)
            CreationTimes.Remove(path);
    }

    public static void Clear()
    {
        lock (CreationTimes)
            CreationTimes.Clear();
    }
}
