using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OnePieceMap.Domain.Entities;

namespace OnePieceMap.Infrastructure.Data.Configurations;

public class CharacterVersionConfiguration : IEntityTypeConfiguration<CharacterVersion>
{
    public void Configure(EntityTypeBuilder<CharacterVersion> builder)
    {
        builder.HasIndex(cv => new { cv.CharacterId, cv.ArcId }).IsUnique();
        builder.Property(cv => cv.Translations).ConfigureTranslations();
        builder.Property(cv => cv.ImageCredit)
            .HasColumnType("jsonb")
            .HasConversion(
                credit => JsonSerializer.Serialize(credit, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<ImageCredit>(json, (JsonSerializerOptions?)null));

        builder.HasOne(cv => cv.Character)
            .WithMany(c => c.Versions)
            .HasForeignKey(cv => cv.CharacterId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(cv => cv.Arc)
            .WithMany(a => a.CharacterVersions)
            .HasForeignKey(cv => cv.ArcId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(cv => cv.Faction)
            .WithMany(f => f.CharacterVersions)
            .HasForeignKey(cv => cv.FactionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
