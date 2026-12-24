using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace Chatbot.Infrastructure.Persistence.Repositories;

internal sealed class UserRepository(ChatbotDbContext context) : IUserRepository
{
    public Task<User?> FindByEmailAsync(string normalisedEmail, CancellationToken cancellationToken) =>
        context.Users.FirstOrDefaultAsync(u => u.Email == normalisedEmail, cancellationToken);

    public Task<User?> FindByIdAsync(Guid userId, CancellationToken cancellationToken) =>
        context.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

    public Task<bool> EmailExistsAsync(string normalisedEmail, CancellationToken cancellationToken) =>
        context.Users.AnyAsync(u => u.Email == normalisedEmail, cancellationToken);

    public void Add(User user) => context.Users.Add(user);
}
