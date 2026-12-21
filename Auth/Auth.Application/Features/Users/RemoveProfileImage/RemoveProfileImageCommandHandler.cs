using Auth.Application.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.RemoveProfileImage;

/// <summary>Handler for <see cref="RemoveProfileImageCommand"/>.</summary>
public class RemoveProfileImageCommandHandler : IRequestHandler<RemoveProfileImageCommand, ErrorOr<Success>>
{
    private readonly IUserRepository _userRepository;
    private readonly AccountActionPolicy _accountActionPolicy;
    private readonly IImageStorageService _imageStorage;
    private readonly IPublisher _publisher;

    public RemoveProfileImageCommandHandler(
        IUserRepository userRepository,
        AccountActionPolicy accountActionPolicy,
        IImageStorageService imageStorage,
        IPublisher publisher)
    {
        _userRepository = userRepository;
        _accountActionPolicy = accountActionPolicy;
        _imageStorage = imageStorage;
        _publisher = publisher;
    }

    public async Task<ErrorOr<Success>> Handle(
        RemoveProfileImageCommand request, CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetByIdAsync(request.UserId, cancellationToken);
        if (user == null)
        {
            return UserErrors.NotFound(request.UserId);
        }

        // The account rules; one's own image always passes the second.
        var allowed = await _accountActionPolicy.EnsureAllowedAsync(
            new AccountActionRequest(request.ActingUserId, user.Id, AccountAction.ProfileImage), cancellationToken);
        if (allowed.IsError)
        {
            return allowed.Errors;
        }

        var oldKey = user.ProfileImageUrl;
        user.RemoveProfileImage(request.ActingUserId);
        await _userRepository.UpdateAsync(user, cancellationToken);

        // Somebody else's picture is an administrator's act: recorded, and its owner told. One's own is neither.
        if (request.ActingUserId != user.Id && !string.IsNullOrEmpty(oldKey))
        {
            await _publisher.Publish(
                new UserProfileImageChangedEvent(user.Id, Removed: true, request.ActingUserId), CancellationToken.None);
        }

        await _imageStorage.DeleteImageAsync(oldKey, cancellationToken);

        return Result.Success;
    }
}
