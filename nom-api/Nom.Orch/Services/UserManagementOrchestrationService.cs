using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nom.Data;
using Nom.Data.Person;
using Nom.Data.Plan;
using Nom.Data.Reference;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Person;
using Nom.Orch.Models.Privacy;
using Nom.Orch.Models.UserManagement;
using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.IO;
using System.Threading.Tasks;
using Microsoft.IdentityModel.Tokens;
namespace Nom.Orch.Services
{
    public class UserManagementOrchestrationService : IUserManagementOrchestrationService
    {
        private readonly UserManager<IdentityUser> _userManager;
        private readonly ILogger<UserManagementOrchestrationService> _logger;
        private readonly ApplicationDbContext _context;
        private readonly IPersonOrchestrationService _personOrchestrationService;

        public UserManagementOrchestrationService(
            UserManager<IdentityUser> userManager,
            ILogger<UserManagementOrchestrationService> logger,
            ApplicationDbContext context,
            IPersonOrchestrationService personOrchestrationService)
        {
            _userManager = userManager;
            _logger = logger;
            _context = context;
            _personOrchestrationService = personOrchestrationService;
        }

        private const string CanManageUserRolesClaim = "CanManageUserRoles";

        public async Task UpdateUserClaimsAsync(UpdateUserClaimsRequest request, string actingUserId)
        {
            var user = await _userManager.FindByIdAsync(request.UserId);
            if (user == null)
                throw new KeyNotFoundException($"User with ID {request.UserId} not found.");

            if (!request.CanManageUserRoles && await HoldsUserRolesClaimAsync(user))
            {
                if (user.Id == actingUserId)
                    throw new InvalidOperationException("You cannot remove your own user & role management access. Ask another admin to do it.");
                await EnsureAnotherUserRolesHolderAsync(user.Id);
            }

            // Update each claim
            await UpdateClaimAsync(user, "CanManageCuration", request.CanManageCuration);
            await UpdateClaimAsync(user, "CanManageUserRoles", request.CanManageUserRoles);

            _logger.LogInformation("Updated claims for user {UserId}", request.UserId);
        }

        public async Task<UserClaimsResponseModel> GetUserClaimsAsync(string userId)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
                throw new KeyNotFoundException($"User with ID {userId} not found.");

            var claims = await _userManager.GetClaimsAsync(user);
            return new UserClaimsResponseModel
            {
                UserId = userId,
                CanManageCuration = claims.Any(c => c.Type == "CanManageCuration" && c.Value == "true"),
                CanManageUserRoles = claims.Any(c => c.Type == "CanManageUserRoles" && c.Value == "true"),
            };
        }

        private async Task<bool> HoldsUserRolesClaimAsync(IdentityUser user)
        {
            var claims = await _userManager.GetClaimsAsync(user);
            return claims.Any(c => c.Type == CanManageUserRolesClaim && c.Value == "true");
        }

        private async Task EnsureAnotherUserRolesHolderAsync(string userId)
        {
            var holders = await _userManager.GetUsersForClaimAsync(new Claim(CanManageUserRolesClaim, "true"));
            if (!holders.Any(h => h.Id != userId))
                throw new InvalidOperationException("This is the last user who can manage users & roles. Grant that access to someone else first.");
        }

        private async Task UpdateClaimAsync(IdentityUser user, string claimType, bool hasClaim)
        {
            var existingClaim = (await _userManager.GetClaimsAsync(user))
                .FirstOrDefault(c => c.Type == claimType);

            if (hasClaim && existingClaim == null)
            {
                await _userManager.AddClaimAsync(user, new Claim(claimType, "true"));
            }
            else if (!hasClaim && existingClaim != null)
            {
                await _userManager.RemoveClaimAsync(user, existingClaim);
            }
        }

        // User CRUD operations
        public async Task<UserResponseModel?> GetCurrentUserAsync(string userId)
        {
            return await GetUserByIdAsync(userId);
        }

        public async Task<UserResponseModel> GetUserByIdAsync(string userId)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
                return null;

            // Get user's recipe count from database
            // First get the person entity for this user
            var person = await _context.Persons
                .FirstOrDefaultAsync(p => p.UserId == userId);
            
            var recipeCount = 0;
            if (person != null)
            {
                recipeCount = await _context.Recipes
                    .Where(r => r.AuthorId == person.Id)
                    .CountAsync();
            }

            // Stored user claims only (granted via _GrantInitialAdminClaims.sql or user
            // management) -- deliberately not the per-household claims derived at sign-in.
            var storedClaims = await _userManager.GetClaimsAsync(user);
            var canManageCuration = storedClaims.Any(c => c.Type == "CanManageCuration" && c.Value == "true");
            var canManageUserRoles = storedClaims.Any(c => c.Type == CanManageUserRolesClaim && c.Value == "true");

            return new UserResponseModel
            {
                Id = user.Id,
                Username = user.UserName ?? string.Empty,
                Email = user.Email ?? string.Empty,
                EmailConfirmed = user.EmailConfirmed,
                PhoneNumber = user.PhoneNumber,
                PhoneNumberConfirmed = user.PhoneNumberConfirmed,
                TwoFactorEnabled = user.TwoFactorEnabled,
                LockoutEnd = user.LockoutEnd?.DateTime,
                LockoutEnabled = user.LockoutEnabled,
                AccessFailedCount = user.AccessFailedCount,
                FullName = person?.Name,
                IsActive = user.LockoutEnd == null || user.LockoutEnd <= DateTimeOffset.UtcNow,
                CreatedDate = person?.CreatedDate,
                RecipeCount = recipeCount,
                CanManage = canManageUserRoles,
                IsAdmin = canManageCuration || canManageUserRoles
            };
        }

        public async Task<List<UserResponseModel>> GetAllUsersAsync()
        {
            var users = await _userManager.Users.OrderBy(u => u.Email).ToListAsync();

            var persons = await _context.Persons
                .Where(p => p.UserId != null)
                .Select(p => new { p.Id, p.UserId, p.Name, p.CreatedDate })
                .ToListAsync();
            var personByUser = persons
                .GroupBy(p => p.UserId!)
                .ToDictionary(g => g.Key, g => g.OrderBy(p => p.Id).First());

            var personIds = personByUser.Values.Select(p => p.Id).ToList();
            var recipeCounts = await _context.Recipes
                .Where(r => personIds.Contains(r.AuthorId))
                .GroupBy(r => r.AuthorId)
                .Select(g => new { AuthorId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.AuthorId, x => x.Count);

            var adminClaims = await _context.UserClaims
                .Where(c => (c.ClaimType == "CanManageCuration" || c.ClaimType == CanManageUserRolesClaim) && c.ClaimValue == "true")
                .Select(c => new { c.UserId, c.ClaimType })
                .ToListAsync();
            var claimsByUser = adminClaims
                .GroupBy(c => c.UserId)
                .ToDictionary(g => g.Key, g => g.Select(c => c.ClaimType).ToHashSet());

            var now = DateTimeOffset.UtcNow;
            return users.Select(user =>
            {
                personByUser.TryGetValue(user.Id, out var person);
                claimsByUser.TryGetValue(user.Id, out var claimTypes);
                var canManageUserRoles = claimTypes?.Contains(CanManageUserRolesClaim) == true;

                return new UserResponseModel
                {
                    Id = user.Id,
                    Username = user.UserName ?? string.Empty,
                    Email = user.Email ?? string.Empty,
                    FullName = person?.Name,
                    EmailConfirmed = user.EmailConfirmed,
                    PhoneNumber = user.PhoneNumber,
                    PhoneNumberConfirmed = user.PhoneNumberConfirmed,
                    TwoFactorEnabled = user.TwoFactorEnabled,
                    LockoutEnd = user.LockoutEnd?.DateTime,
                    LockoutEnabled = user.LockoutEnabled,
                    AccessFailedCount = user.AccessFailedCount,
                    IsActive = user.LockoutEnd == null || user.LockoutEnd <= now,
                    CreatedDate = person?.CreatedDate,
                    RecipeCount = person != null && recipeCounts.TryGetValue(person.Id, out var count) ? count : 0,
                    CanManage = canManageUserRoles,
                    IsAdmin = claimTypes is { Count: > 0 }
                };
            }).ToList();
        }

        public async Task<UserResponseModel> CreateUserAsync(CreateUserRequestModel request)
        {
            var user = new IdentityUser
            {
                UserName = request.Username,
                Email = request.Email,
                EmailConfirmed = false // Default to false, will be confirmed later
            };

            var result = await _userManager.CreateAsync(user, request.Password);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException($"Failed to create user: {string.Join(", ", result.Errors.Select(e => e.Description))}");
            }

            return await GetUserByIdAsync(user.Id);
        }

        public async Task<UserResponseModel> UpdateUserAsync(string userId, UpdateUserRequestModel request)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
                throw new KeyNotFoundException($"User with ID {userId} not found.");

            user.UserName = request.Username ?? user.UserName;
            user.Email = request.Email ?? user.Email;

            var result = await _userManager.UpdateAsync(user);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException($"Failed to update user: {string.Join(", ", result.Errors.Select(e => e.Description))}");
            }

            return await GetUserByIdAsync(user.Id);
        }

        public async Task DeleteUserAsync(string userId, string actingUserId)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
                throw new KeyNotFoundException($"User with ID {userId} not found.");

            if (user.Id == actingUserId)
                throw new InvalidOperationException("You cannot delete your own account from user management.");
            if (await HoldsUserRolesClaimAsync(user))
                await EnsureAnotherUserRolesHolderAsync(user.Id);

            var result = await _userManager.DeleteAsync(user);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException($"Failed to delete user: {string.Join(", ", result.Errors.Select(e => e.Description))}");
            }
        }

        public async Task<List<UserRatingResponseModel>> GetUserRatingsAsync(string userId)
        {
            // First get the person entity for this user
            var person = await _context.Persons
                .FirstOrDefaultAsync(p => p.UserId == userId);
            
            if (person == null)
                return new List<UserRatingResponseModel>();

            var ratings = await _context.RecipeRatings
                .Where(r => r.RaterId == person.Id)
                .OrderByDescending(r => r.CreatedDate)
                .ToListAsync();

            return await RatedAsync(ratings, r => r.Rating >= 4);
        }

        public async Task<UserRatingResponseModel> GetUserRatingForRecipeAsync(string userId, long recipeId)
        {
            // First get the person entity for this user
            var person = await _context.Persons
                .FirstOrDefaultAsync(p => p.UserId == userId);
            
            if (person == null)
                return null;

            var rating = await _context.RecipeRatings
                .Include(r => r.Recipe)
                .FirstOrDefaultAsync(r => r.RaterId == person.Id && r.RecipeId == recipeId);

            if (rating == null)
                return null;

            return new UserRatingResponseModel
            {
                Id = rating.Id,
                RecipeId = rating.RecipeId,
                RecipeName = rating.Recipe?.Name ?? "Unknown Recipe",
                RecipeImage = rating.Recipe?.Image ?? "",
                Rating = rating.Rating,
                Comment = null, // RecipeRatingEntity doesn't have a Comment property
                CreatedDate = rating.CreatedDate,
                IsFavorite = rating.Rating >= 4
            };
        }

        public async Task<List<UserRatingResponseModel>> GetUserFavoritesAsync(string userId)
        {
            // First get the person entity for this user
            var person = await _context.Persons
                .FirstOrDefaultAsync(p => p.UserId == userId);
            
            if (person == null)
                return new List<UserRatingResponseModel>();

            // Get recipes that the user has rated highly (4+ stars) as favorites
            var favorites = await _context.RecipeRatings
                .Where(r => r.RaterId == person.Id && r.Rating >= 4)
                .OrderByDescending(r => r.Rating)
                .ThenByDescending(r => r.CreatedDate)
                .ToListAsync();

            return await RatedAsync(favorites, _ => true);
        }

        /// <summary>
        /// The person's ratings with their recipes; a rating of a removed recipe (taken from a forbidden or permission-needed source) stays, with
        /// the recipe's title, its source link and the plain note, never its wording or image.
        /// </summary>
        private async Task<List<UserRatingResponseModel>> RatedAsync(List<Nom.Data.Recipe.RecipeRatingEntity> ratings, Func<Nom.Data.Recipe.RecipeRatingEntity, bool> favourite)
        {
            var ids = ratings.Select(r => r.RecipeId).Distinct().ToList();
            var recipes = await _context.Recipes.AsNoTracking().Where(r => ids.Contains(r.Id))
                .Select(r => new { r.Id, r.Name, r.Image }).ToDictionaryAsync(r => r.Id);
            var removed = await RecipeRemovalService.RemovedAsync(_context, ids.Where(id => !recipes.ContainsKey(id)));
            var list = new List<UserRatingResponseModel>();
            foreach (var r in ratings)
            {
                var recipe = recipes.GetValueOrDefault(r.RecipeId);
                var gone = removed.GetValueOrDefault(r.RecipeId);
                if (recipe == null && gone == null) continue;
                list.Add(new UserRatingResponseModel
                {
                    Id = r.Id,
                    RecipeId = r.RecipeId,
                    RecipeName = gone?.Title ?? recipe?.Name ?? "Unknown Recipe",
                    RecipeImage = gone != null ? "" : recipe?.Image ?? "",
                    Rating = r.Rating,
                    CreatedDate = r.CreatedDate,
                    IsFavorite = favourite(r),
                    RecipeRemoved = gone != null,
                    RecipeSourceUrl = gone?.SourceUrl,
                    RecipeRemovedNote = gone == null ? null : RecipeRemovalService.RemovedNote,
                });
            }

            return list;
        }

        public async Task<bool> ChangePasswordAsync(string userId, ChangePasswordRequestModel request)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
                return false;

            var result = await _userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
            return result.Succeeded;
        }

        public async Task<UserResponseModel> RegisterUserAsync(RegisterUserRequestModel request)
        {
            // Use email as username if username is not provided
            var username = !string.IsNullOrWhiteSpace(request.Username) ? request.Username : request.Email;

            var user = new IdentityUser
            {
                UserName = username,
                Email = request.Email,
                EmailConfirmed = false
            };

            var result = await _userManager.CreateAsync(user, request.Password);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException($"Failed to register user: {string.Join(", ", result.Errors.Select(e => e.Description))}");
            }

            // Always create a PersonEntity for the new user
            try
            {
                var personName = !string.IsNullOrWhiteSpace(request.FullName)
                    ? request.FullName
                    : request.Email.Split('@')[0]; // Use email prefix as fallback name

                await _personOrchestrationService.SetupNewRegisteredPersonAsync(user.Id, personName);
                _logger.LogInformation("Created person for user {UserId} during registration", user.Id);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create person for user {UserId} during registration", user.Id);
                // Don't fail the registration if person creation fails
            }

            return await GetUserByIdAsync(user.Id);
        }

        private const int MaxUserImageBytes = 5 * 1024 * 1024;
        private static readonly string[] UserImageExtensions = { ".jpg", ".png", ".webp" };

        private static string? DetectImageExtension(byte[] data)
        {
            if (data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
                return ".jpg";
            if (data.Length > 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
                return ".png";
            if (data.Length > 12 && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F'
                && data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P')
                return ".webp";
            return null;
        }

        public async Task<string> UploadUserImageAsync(string userId, byte[] imageData)
        {
            if (imageData == null || imageData.Length == 0)
                throw new ArgumentException("Image data is required.");
            if (imageData.Length > MaxUserImageBytes)
                throw new ArgumentException("Image exceeds the 5 MB size limit.");

            var extension = DetectImageExtension(imageData)
                ?? throw new ArgumentException("Unsupported image format. Only JPEG, PNG, and WebP are accepted.");

            var imagesDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wwwroot", "user-images");
            Directory.CreateDirectory(imagesDir);

            // Remove any previous image with a different extension before writing the new one.
            foreach (var ext in UserImageExtensions)
            {
                var stale = Path.Combine(imagesDir, $"{userId}{ext}");
                if (ext != extension && File.Exists(stale))
                    File.Delete(stale);
            }

            var fileName = $"{userId}{extension}";
            var filePath = Path.Combine(imagesDir, fileName);
            await File.WriteAllBytesAsync(filePath, imageData);

            _logger.LogInformation("Saved user image for {UserId} ({Size} bytes)", userId, imageData.Length);
            return $"/user-images/{fileName}";
        }

        public async Task<bool> DeleteUserImageAsync(string userId)
        {
            var imagesDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wwwroot", "user-images");
            var deleted = false;
            foreach (var ext in UserImageExtensions)
            {
                var filePath = Path.Combine(imagesDir, $"{userId}{ext}");
                if (File.Exists(filePath))
                {
                    await Task.Run(() => File.Delete(filePath));
                    deleted = true;
                }
            }

            if (deleted)
                _logger.LogInformation("Deleted user image for {UserId}", userId);
            return deleted;
        }

        public async Task<List<ApiTokenResponseModel>> GetUserApiTokensAsync(string userId)
        {
            return await _context.ApiTokens
                .Where(t => t.UserId == userId && t.IsActive)
                .OrderByDescending(t => t.CreatedDate)
                .Select(t => new ApiTokenResponseModel
                {
                    Id = t.Id.ToString(),
                    Name = t.Name,
                    Description = t.Description,
                    CreatedDate = t.CreatedDate,
                    LastUsedDate = t.LastUsedDate,
                    IsActive = t.IsActive
                })
                .ToListAsync();
        }

        public async Task<ApiTokenResponseModel> CreateApiTokenAsync(string userId, CreateApiTokenRequestModel request)
        {
            var rawToken = $"nom_{Guid.NewGuid():N}";
            var tokenHash = HashToken(rawToken);

            var entity = new ApiTokenEntity
            {
                UserId = userId,
                Name = request.Name.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                TokenHash = tokenHash,
                IsActive = true,
                CreatedDate = DateTime.UtcNow
            };

            _context.ApiTokens.Add(entity);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Created API token '{Name}' for user {UserId}", request.Name, userId);

            return new ApiTokenResponseModel
            {
                Id = entity.Id.ToString(),
                Name = entity.Name,
                Description = entity.Description,
                Token = rawToken, // Only returned once at creation
                CreatedDate = entity.CreatedDate,
                LastUsedDate = null,
                IsActive = true
            };
        }

        public async Task DeleteApiTokenAsync(string userId, string tokenId)
        {
            if (!long.TryParse(tokenId, out var id))
                return;

            var token = await _context.ApiTokens
                .FirstOrDefaultAsync(t => t.Id == id && t.UserId == userId);

            if (token != null)
            {
                token.IsActive = false;
                await _context.SaveChangesAsync();
                _logger.LogInformation("Deactivated API token {TokenId} for user {UserId}", tokenId, userId);
            }
        }

        private static string HashToken(string token)
        {
            using var sha256 = System.Security.Cryptography.SHA256.Create();
            var bytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(token));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

    }
}