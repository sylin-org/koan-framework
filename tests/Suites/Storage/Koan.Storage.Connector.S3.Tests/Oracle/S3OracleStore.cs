namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>
/// The oracle's in-memory S3 state: buckets (which never pre-exist), objects ordered by key in binary order as
/// ListObjectsV2 returns them, and in-flight multipart uploads. One lock serializes every mutation.
/// </summary>
public sealed class S3OracleStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, SortedDictionary<string, S3StoredObject>> _buckets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Upload> _uploads = new(StringComparer.Ordinal);

    /// <summary>Creates the bucket; false when it already existed.</summary>
    public bool CreateBucket(string bucket)
    {
        lock (_gate)
        {
            if (_buckets.ContainsKey(bucket)) return false;
            _buckets[bucket] = new SortedDictionary<string, S3StoredObject>(StringComparer.Ordinal);
            return true;
        }
    }

    public bool BucketExists(string bucket)
    {
        lock (_gate) return _buckets.ContainsKey(bucket);
    }

    public IReadOnlyList<string> BucketNames()
    {
        lock (_gate) return _buckets.Keys.Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Deletes an empty bucket. Returns null when it does not exist, false when it still holds objects.</summary>
    public bool? DeleteBucket(string bucket)
    {
        lock (_gate)
        {
            if (!_buckets.TryGetValue(bucket, out var objects)) return null;
            if (objects.Count > 0) return false;
            _buckets.Remove(bucket);
            return true;
        }
    }

    public bool TryGet(string bucket, string key, out S3StoredObject stored)
    {
        lock (_gate)
        {
            if (_buckets.TryGetValue(bucket, out var objects) && objects.TryGetValue(key, out var found))
            {
                stored = found;
                return true;
            }

            stored = null!;
            return false;
        }
    }

    /// <summary>Stores the object; false (and nothing stored) when the bucket does not exist.</summary>
    public bool Put(string bucket, string key, S3StoredObject stored)
    {
        lock (_gate)
        {
            if (!_buckets.TryGetValue(bucket, out var objects)) return false;
            objects[key] = stored;
            return true;
        }
    }

    public bool Remove(string bucket, string key)
    {
        lock (_gate) return _buckets.TryGetValue(bucket, out var objects) && objects.Remove(key);
    }

    /// <summary>Every key in the bucket, in binary order; empty when the bucket does not exist.</summary>
    public IReadOnlyList<string> Keys(string bucket)
    {
        lock (_gate) return _buckets.TryGetValue(bucket, out var objects) ? objects.Keys.ToArray() : [];
    }

    /// <summary>Every object in the bucket, in binary key order.</summary>
    public IReadOnlyList<KeyValuePair<string, S3StoredObject>> Snapshot(string bucket)
    {
        lock (_gate) return _buckets.TryGetValue(bucket, out var objects) ? objects.ToArray() : [];
    }

    public string InitiateUpload(string bucket, string key, string contentType)
    {
        var uploadId = Guid.NewGuid().ToString("N");
        lock (_gate) _uploads[uploadId] = new Upload(bucket, key, contentType);
        return uploadId;
    }

    /// <summary>Stores one part; false when no such upload exists for this bucket and key.</summary>
    public bool TryStorePart(string uploadId, string bucket, string key, int partNumber, byte[] data, string etag)
    {
        lock (_gate)
        {
            if (!_uploads.TryGetValue(uploadId, out var upload) || !upload.Matches(bucket, key)) return false;
            upload.Parts[partNumber] = (data, etag);
            return true;
        }
    }

    /// <summary>Takes the upload's parts for completion; null when no such upload exists for this bucket and key.</summary>
    public (string ContentType, IReadOnlyDictionary<int, (byte[] Data, string ETag)> Parts)? PeekUpload(string uploadId, string bucket, string key)
    {
        lock (_gate)
        {
            if (!_uploads.TryGetValue(uploadId, out var upload) || !upload.Matches(bucket, key)) return null;
            return (upload.ContentType, new Dictionary<int, (byte[] Data, string ETag)>(upload.Parts));
        }
    }

    public bool RemoveUpload(string uploadId, string bucket, string key)
    {
        lock (_gate)
        {
            if (!_uploads.TryGetValue(uploadId, out var upload) || !upload.Matches(bucket, key)) return false;
            return _uploads.Remove(uploadId);
        }
    }

    public int OpenUploadCount
    {
        get { lock (_gate) return _uploads.Count; }
    }

    private sealed class Upload(string bucket, string key, string contentType)
    {
        public string ContentType { get; } = contentType;
        public Dictionary<int, (byte[] Data, string ETag)> Parts { get; } = new();

        public bool Matches(string candidateBucket, string candidateKey)
            => string.Equals(bucket, candidateBucket, StringComparison.Ordinal)
               && string.Equals(key, candidateKey, StringComparison.Ordinal);
    }
}
