using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Google.Apis.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using SplitMate.Application.Common;
using SplitMate.Application.Contracts;
using SplitMate.Domain.Entities;
using SplitMate.Infrastructure.Identity;
using SplitMate.Infrastructure.Persistence.Context;

namespace SplitMate.Infrastructure.Services;

internal sealed class AuthService(
    SplitMateDbContext db,
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    IEmailSender emailSender,
    IOptions<JwtOptions> jwtOptions,
    IOptions<AppOptions> appOptions,
    IOptions<GoogleAuthOptions> googleOptions,
    IOtpSender otpSender,
    PhoneCodeStore phoneCodes,
    ILogger<AuthService> logger) : IAuthService
{
    private readonly JwtOptions jwt = jwtOptions.Value;

    public async Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken ct)
    {
        var email = (request.Email ?? string.Empty).Trim();
        var name = (request.Name ?? string.Empty).Trim();
        if (name.Length is 0 or > 100) throw new ValidationException("Enter your name (up to 100 characters).");
        if (!UserDirectory.IsValidEmail(email)) throw new ValidationException("Enter a valid email address.");
        var currency = Currencies.Normalize(request.DefaultCurrency);

        var user = await userManager.FindByEmailAsync(email);
        if (user is not null && !user.IsPlaceholder)
            throw new ConflictException("An account with this email already exists. Try logging in.");

        if (user is null)
        {
            user = new ApplicationUser { UserName = email, Email = email, DisplayName = name, DefaultCurrency = currency };
            EnsureSucceeded(await userManager.CreateAsync(user, request.Password ?? string.Empty));
        }
        else
        {
            // Claim the placeholder account someone created when they added this email.
            EnsureSucceeded(await userManager.AddPasswordAsync(user, request.Password ?? string.Empty));
            user.DisplayName = name;
            user.DefaultCurrency = currency;
            user.IsPlaceholder = false;
            EnsureSucceeded(await userManager.UpdateAsync(user));
        }

        return await IssueTokensAsync(user, ct);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        var user = await userManager.FindByEmailAsync((request.Email ?? string.Empty).Trim());
        if (user is null || user.IsPlaceholder)
            throw new UnauthorizedException("Incorrect email or password.");

        if (await userManager.IsLockedOutAsync(user))
            throw new UnauthorizedException("Too many failed attempts. Try again in a few minutes or reset your password.");

        if (!await userManager.HasPasswordAsync(user))
            throw new UnauthorizedException("This account uses Google sign-in. Continue with Google, or reset your password to set one.");

        if (!await userManager.CheckPasswordAsync(user, request.Password ?? string.Empty))
        {
            await userManager.AccessFailedAsync(user);
            throw new UnauthorizedException("Incorrect email or password.");
        }

        await userManager.ResetAccessFailedCountAsync(user);
        return await IssueTokensAsync(user, ct);
    }

    public async Task<AuthResponse> GoogleLoginAsync(GoogleLoginRequest request, CancellationToken ct)
    {
        var clientId = googleOptions.Value.ClientId;
        if (string.IsNullOrWhiteSpace(clientId)) throw new ValidationException("Google sign-in is not configured.");

        GoogleJsonWebSignature.Payload payload;
        try
        {
            payload = await GoogleJsonWebSignature.ValidateAsync(
                request.IdToken, new GoogleJsonWebSignature.ValidationSettings { Audience = [clientId] });
        }
        catch (InvalidJwtException)
        {
            throw new UnauthorizedException("Google sign-in failed. Please try again.");
        }

        if (!payload.EmailVerified) throw new UnauthorizedException("Your Google email address is not verified.");

        var user = await userManager.FindByEmailAsync(payload.Email);
        if (user is null)
        {
            user = new ApplicationUser
            {
                UserName = payload.Email,
                Email = payload.Email,
                EmailConfirmed = true,
                DisplayName = string.IsNullOrWhiteSpace(payload.Name) ? payload.Email.Split('@')[0] : payload.Name
            };
            EnsureSucceeded(await userManager.CreateAsync(user));
        }
        else if (user.IsPlaceholder || !user.EmailConfirmed)
        {
            user.IsPlaceholder = false;
            user.EmailConfirmed = true;
            if (!string.IsNullOrWhiteSpace(payload.Name) && user.DisplayName == user.Email!.Split('@')[0])
                user.DisplayName = payload.Name;
            EnsureSucceeded(await userManager.UpdateAsync(user));
        }

        return await IssueTokensAsync(user, ct);
    }

    // ---------- phone login (code by WhatsApp, or SMS as a fallback) ----------

    public async Task<PhoneStartResponse> StartPhoneLoginAsync(PhoneNumberRequest request, CancellationToken ct)
    {
        if (!otpSender.IsEnabled) throw new ValidationException("Phone sign-in isn't set up on this server yet.");
        var phone = PhoneNumbers.Normalize(request.PhoneNumber);
        var code = phoneCodes.Issue(phone);
        await otpSender.SendCodeAsync(phone, code, ct);
        return new PhoneStartResponse(otpSender.Channel,
            (int)PhoneCodeStore.CodeLifetime.TotalSeconds, (int)PhoneCodeStore.ResendAfter.TotalSeconds);
    }

    public async Task<PhoneVerifyResponse> VerifyPhoneLoginAsync(VerifyPhoneRequest request, CancellationToken ct)
    {
        var phone = PhoneNumbers.Normalize(request.PhoneNumber);
        if (!phoneCodes.Verify(phone, request.Code))
            throw new UnauthorizedException("That code is wrong or has expired. Check it, or send a new one.");

        var user = await FindByPhoneAsync(phone, ct);
        if (user is null) return new PhoneVerifyResponse(null, phoneCodes.CreateRegistration(phone));
        return new PhoneVerifyResponse(await IssueTokensAsync(user, ct), null);
    }

    public async Task<AuthResponse> RegisterWithPhoneAsync(PhoneRegisterRequest request, CancellationToken ct)
    {
        var name = (request.Name ?? string.Empty).Trim();
        if (name.Length is 0 or > 100) throw new ValidationException("Enter your name (up to 100 characters).");
        var email = (request.Email ?? string.Empty).Trim();
        if (email.Length > 0 && !UserDirectory.IsValidEmail(email)) throw new ValidationException("Enter a valid email address, or leave it empty.");

        var phone = phoneCodes.TakeRegistration(request.RegistrationToken)
                    ?? throw new UnauthorizedException("Your code has expired. Please verify your number again.");

        // Someone may have finished signing up with this number in the meantime.
        var user = await FindByPhoneAsync(phone, ct);
        if (user is not null) return await IssueTokensAsync(user, ct);

        var currency = Currencies.Normalize(request.DefaultCurrency);
        var existing = email.Length > 0 ? await userManager.FindByEmailAsync(email) : null;
        if (existing is not null && !existing.IsPlaceholder)
            throw new ConflictException("An account with this email already exists. Log in with your email, then add your phone number in Notifications.");

        if (existing is not null)
        {
            // Claim the placeholder created when a friend added this email.
            user = existing;
            user.DisplayName = name;
            user.DefaultCurrency = currency;
            user.IsPlaceholder = false;
        }
        else
        {
            var accountEmail = email.Length > 0 ? email : PhoneNumbers.PhoneOnlyEmail(phone);
            user = new ApplicationUser { UserName = accountEmail, Email = accountEmail, DisplayName = name, DefaultCurrency = currency };
            EnsureSucceeded(await userManager.CreateAsync(user));
        }

        user.PhoneNumber = phone;
        user.PhoneNumberConfirmed = true;
        EnsureSucceeded(await userManager.UpdateAsync(user));
        return await IssueTokensAsync(user, ct);
    }

    private Task<ApplicationUser?> FindByPhoneAsync(string phone, CancellationToken ct) =>
        userManager.Users.Where(u => u.PhoneNumber == phone && u.PhoneNumberConfirmed)
            .OrderBy(u => u.CreatedAtUtc).FirstOrDefaultAsync(ct);

    public async Task<AuthResponse> RefreshAsync(RefreshRequest request, CancellationToken ct)
    {
        var hash = Hash(request.RefreshToken ?? string.Empty);
        var token = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct)
                    ?? throw new UnauthorizedException("Your session has expired. Please log in again.");

        if (!token.IsActive)
        {
            // A short grace window avoids logging everyone out when two tabs refresh at the same moment.
            if (token.ReplacedByTokenHash is not null && token.RevokedAtUtc < DateTime.UtcNow.AddMinutes(-1))
            {
                // A rotated token was reused: assume it was stolen and end every session for this user.
                logger.LogWarning("Refresh token reuse detected for user {UserId}", token.UserId);
                await db.RefreshTokens
                    .Where(t => t.UserId == token.UserId && t.RevokedAtUtc == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow), ct);
            }
            throw new UnauthorizedException("Your session has expired. Please log in again.");
        }

        var user = await userManager.FindByIdAsync(token.UserId.ToString())
                   ?? throw new UnauthorizedException("Your session has expired. Please log in again.");

        var response = await IssueTokensAsync(user, ct, replacing: token);
        return response;
    }

    public async Task LogoutAsync(RefreshRequest request, CancellationToken ct)
    {
        var hash = Hash(request.RefreshToken ?? string.Empty);
        await db.RefreshTokens
            .Where(t => t.TokenHash == hash && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow), ct);
    }

    public async Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken ct)
    {
        var user = await userManager.FindByEmailAsync((request.Email ?? string.Empty).Trim());
        if (user is null || user.IsPlaceholder) return; // Don't reveal whether the account exists.

        var token = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(await userManager.GeneratePasswordResetTokenAsync(user)));
        var link = $"{appOptions.Value.ClientUrl.TrimEnd('/')}/reset-password?email={Uri.EscapeDataString(user.Email!)}&token={token}";

        if (!emailSender.IsEnabled)
            logger.LogWarning("Email is not configured. Password reset link for {Email}: {Link}", user.Email, link);

        await emailSender.SendAsync(
            user.Email!,
            "Reset your Nuvoro password",
            $"""
            <p>Hi {Mapping.Html(user.DisplayName)},</p>
            <p>Someone asked to reset the password for your Nuvoro account.</p>
            <p><a href="{link}">Choose a new password</a></p>
            <p>If this wasn't you, you can ignore this email.</p>
            """,
            ct);
    }

    public async Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct)
    {
        var user = await userManager.FindByEmailAsync((request.Email ?? string.Empty).Trim());
        if (user is null || user.IsPlaceholder) throw new ValidationException("This reset link is invalid or has expired.");

        string token;
        try
        {
            token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(request.Token ?? string.Empty));
        }
        catch (FormatException)
        {
            throw new ValidationException("This reset link is invalid or has expired.");
        }

        var result = await userManager.ResetPasswordAsync(user, token, request.NewPassword ?? string.Empty);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code == "InvalidToken"))
                throw new ValidationException("This reset link is invalid or has expired.");
            EnsureSucceeded(result);
        }

        // Clicking the emailed link proves the user owns the address.
        user.EmailConfirmed = true;
        await userManager.UpdateAsync(user);
        await userManager.ResetAccessFailedCountAsync(user);
        await userManager.SetLockoutEndDateAsync(user, null);
        await RevokeAllAsync(user.Id, ct);
    }

    public async Task<MeDto> GetMeAsync(CancellationToken ct)
    {
        var user = await CurrentAsync();
        return await ToMeAsync(user);
    }

    public async Task<MeDto> UpdateProfileAsync(UpdateProfileRequest request, CancellationToken ct)
    {
        var name = (request.Name ?? string.Empty).Trim();
        if (name.Length is 0 or > 100) throw new ValidationException("Enter your name (up to 100 characters).");
        var user = await CurrentAsync();
        user.DisplayName = name;
        user.DefaultCurrency = Currencies.Normalize(request.DefaultCurrency, user.DefaultCurrency);
        if (request.UpiId is not null)
        {
            // Null leaves it unchanged (older apps); an empty string removes it.
            var upi = request.UpiId.Trim();
            if (upi.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(upi, @"^[A-Za-z0-9.\-_]{2,256}@[A-Za-z][A-Za-z0-9]{1,63}$"))
                throw new ValidationException("Enter a UPI ID like name@okbank.");
            user.UpiId = upi.Length == 0 ? null : upi;
        }
        EnsureSucceeded(await userManager.UpdateAsync(user));
        return await ToMeAsync(user);
    }

    public async Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct)
    {
        var user = await CurrentAsync();
        if (await userManager.HasPasswordAsync(user))
        {
            var result = await userManager.ChangePasswordAsync(user, request.CurrentPassword ?? string.Empty, request.NewPassword ?? string.Empty);
            if (!result.Succeeded && result.Errors.Any(e => e.Code == "PasswordMismatch"))
                throw new ValidationException("Your current password is incorrect.");
            EnsureSucceeded(result);
        }
        else
        {
            EnsureSucceeded(await userManager.AddPasswordAsync(user, request.NewPassword ?? string.Empty));
        }
    }

    // ---------- helpers ----------

    private async Task<ApplicationUser> CurrentAsync() =>
        await userManager.FindByIdAsync(currentUser.UserId.ToString()) ?? throw new UnauthorizedException("Please log in again.");

    private async Task<MeDto> ToMeAsync(ApplicationUser user) => new(
        user.Id, user.DisplayName, PhoneNumbers.VisibleEmail(user.Email), user.DefaultCurrency,
        await userManager.HasPasswordAsync(user), user.CreatedAtUtc, user.UpiId);

    private async Task<AuthResponse> IssueTokensAsync(ApplicationUser user, CancellationToken ct, RefreshToken? replacing = null)
    {
        var expires = DateTime.UtcNow.AddMinutes(jwt.AccessTokenMinutes);
        var handler = new JsonWebTokenHandler();
        var accessToken = handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = jwt.Issuer,
            Audience = jwt.Audience,
            Expires = expires,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, user.Email ?? string.Empty),
                new Claim(JwtRegisteredClaimNames.Name, user.DisplayName),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
            ]),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)), SecurityAlgorithms.HmacSha256)
        });

        var refreshToken = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
        var refreshHash = Hash(refreshToken);
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id,
            TokenHash = refreshHash,
            ExpiresAtUtc = DateTime.UtcNow.AddDays(jwt.RefreshTokenDays)
        });

        if (replacing is not null)
        {
            replacing.RevokedAtUtc = DateTime.UtcNow;
            replacing.ReplacedByTokenHash = refreshHash;
        }

        // Housekeeping: drop this user's long-dead tokens.
        var cutoff = DateTime.UtcNow.AddDays(-7);
        await db.RefreshTokens
            .Where(t => t.UserId == user.Id && (t.ExpiresAtUtc < cutoff || (t.RevokedAtUtc != null && t.RevokedAtUtc < cutoff)))
            .ExecuteDeleteAsync(ct);

        await db.SaveChangesAsync(ct);
        return new AuthResponse(accessToken, expires, refreshToken, await ToMeAsync(user));
    }

    private Task RevokeAllAsync(Guid userId, CancellationToken ct) =>
        db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow), ct);

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static void EnsureSucceeded(IdentityResult result)
    {
        if (result.Succeeded) return;
        var errors = result.Errors.GroupBy(e => e.Code.Contains("Password") ? "password" : "general")
            .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());
        throw new ValidationException(string.Join(" ", result.Errors.Select(e => e.Description)), errors);
    }
}
