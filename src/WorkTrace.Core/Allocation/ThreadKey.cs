using WorkTrace.Core.Model;

namespace WorkTrace.Core.Allocation;

/// <summary>A billing thread: a topic, or one of the Unassigned / Private / Ignored buckets.</summary>
internal readonly record struct ThreadKey(AllocationBucket Bucket, long? TopicId) : IComparable<ThreadKey>
{
    public static ThreadKey Unassigned { get; } = new(AllocationBucket.Unassigned, null);

    public static ThreadKey Private { get; } = new(AllocationBucket.Private, null);

    public static ThreadKey Ignored { get; } = new(AllocationBucket.Ignored, null);

    public static ThreadKey Topic(long topicId) => new(AllocationBucket.Topic, topicId);

    public bool IsTopic => Bucket == AllocationBucket.Topic;

    public bool IsPrivateOrIgnored => Bucket is AllocationBucket.Private or AllocationBucket.Ignored;

    public static ThreadKey Of(Assignment assignment) => assignment.Disposition switch
    {
        Disposition.Topic when assignment.TopicId is { } id => Topic(id),
        Disposition.Private => Private,
        Disposition.Ignored => Ignored,
        _ => Unassigned,
    };

    public int CompareTo(ThreadKey other)
    {
        var byBucket = Bucket.CompareTo(other.Bucket);
        return byBucket != 0 ? byBucket : Nullable.Compare(TopicId, other.TopicId);
    }
}
