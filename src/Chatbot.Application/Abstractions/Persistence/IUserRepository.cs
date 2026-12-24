using Chatbot.Domain.Users;

namespace Chatbot.Application.Abstractions.Persistence;

public interface IUserRepository
{
    /// <param name="normalisedEmail">Must already be normalised via <see cref="User.NormaliseEmail"/>.</param>
    Task<User?> FindByEmailAsync(string normalisedEmail, CancellationToken cancellationToken);

    Task<User?> FindByIdAsync(Guid userId, CancellationToken cancellationToken);

    Task<bool> EmailExistsAsync(string normalisedEmail, CancellationToken cancellationToken);

    void Add(User user);
}
