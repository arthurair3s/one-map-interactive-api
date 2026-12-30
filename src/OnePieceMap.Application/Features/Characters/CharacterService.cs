using Microsoft.EntityFrameworkCore;
using OnePieceMap.Application.Common;
using OnePieceMap.Application.Common.Exceptions;
using OnePieceMap.Domain.Entities;
using OnePieceMap.Infrastructure.Data;

namespace OnePieceMap.Application.Features.Characters;

public class CharacterService(AppDbContext context)
{
    public async Task<PagedResult<CharacterDto>> GetAllAsync(int page, int pageSize, string? locale = null, CancellationToken ct = default)
    {
        var query = context.Characters.OrderBy(c => c.Name);

        var total = await query.CountAsync(ct);
        var characters = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        var items = characters.Select(c => ToDto(c, locale));

        return new PagedResult<CharacterDto> { Items = items, Total = total, Page = page, PageSize = pageSize };
    }

    public async Task<CharacterDto> GetByIdAsync(int id, string? locale = null, CancellationToken ct = default)
    {
        var character = await context.Characters.FindAsync([id], ct)
            ?? throw new NotFoundException($"Character {id} not found.");

        return ToDto(character, locale);
    }

    public async Task<CharacterDto> CreateAsync(CreateCharacterDto dto)
    {
        await EnsureUniqueSlugAsync(dto.Slug, excludingId: null);

        var character = new Character { Name = dto.Name, Slug = dto.Slug, Translations = dto.Translations };
        context.Characters.Add(character);
        await context.SaveChangesAsync();

        return ToDto(character);
    }

    public async Task<CharacterDto> UpdateAsync(int id, UpdateCharacterDto dto)
    {
        var character = await context.Characters.FindAsync(id)
            ?? throw new NotFoundException($"Character {id} not found.");

        await EnsureUniqueSlugAsync(dto.Slug, excludingId: id);

        character.Name = dto.Name;
        character.Slug = dto.Slug;
        character.Translations = dto.Translations;
        await context.SaveChangesAsync();

        return ToDto(character);
    }

    public async Task DeleteAsync(int id)
    {
        var character = await context.Characters
            .Include(c => c.Versions)
            .FirstOrDefaultAsync(c => c.Id == id)
            ?? throw new NotFoundException($"Character {id} not found.");

        if (character.Versions.Count > 0)
        {
            throw new ConflictException($"Character {id} has {character.Versions.Count} version(s) and cannot be deleted.");
        }

        context.Characters.Remove(character);
        await context.SaveChangesAsync();
    }

    private async Task EnsureUniqueSlugAsync(string slug, int? excludingId)
    {
        var conflict = await context.Characters
            .Where(c => excludingId == null || c.Id != excludingId)
            .AnyAsync(c => c.Slug == slug);

        if (conflict)
        {
            throw new ConflictException($"Another character already uses the slug '{slug}'.");
        }
    }

    private static CharacterDto ToDto(Character c, string? locale = null) =>
        new(c.Id, LocaleResolver.Resolve(c.Name, c.Translations, locale, t => t.Name), c.Slug);
}
