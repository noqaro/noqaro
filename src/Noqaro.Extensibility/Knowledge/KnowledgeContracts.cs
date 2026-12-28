namespace Noqaro.Extensibility;

public sealed record KnowledgeOpened(KnowledgeTopicId TopicId, string? Anchor = null);

public sealed record KnowledgeTopicNotFound(KnowledgeTopicId TopicId);

public union KnowledgeOpenResult(KnowledgeOpened, KnowledgeTopicNotFound);

public interface IKnowledgeBase
{
    Task<KnowledgeOpenResult> OpenAsync(
        KnowledgeTopicId topicId,
        string? anchor = null);
}
