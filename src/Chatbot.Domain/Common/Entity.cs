namespace Chatbot.Domain.Common;

/// <summary>
/// Base class for persisted entities. Identity is the primary key, so two instances
/// loaded by different queries compare equal when they represent the same row.
/// </summary>
public abstract class Entity : IEquatable<Entity>
{
    protected Entity(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new DomainException(DomainErrorCodes.InvalidIdentifier, "Entity identifier must not be empty.");
        }

        Id = id;
    }

    public Guid Id { get; private set; }

    public bool Equals(Entity? other)
    {
        if (other is null)
        {
            return false;
        }

        // Different entity types can never be equal even if the identifiers collide.
        return GetType() == other.GetType() && Id == other.Id;
    }

    public override bool Equals(object? obj) => Equals(obj as Entity);

    public override int GetHashCode() => HashCode.Combine(GetType(), Id);

    public static bool operator ==(Entity? left, Entity? right) => Equals(left, right);

    public static bool operator !=(Entity? left, Entity? right) => !Equals(left, right);
}
