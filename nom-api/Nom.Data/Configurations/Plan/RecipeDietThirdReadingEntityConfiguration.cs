using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nom.Data.Plan;

namespace Nom.Data.Configurations.Plan;

public class RecipeDietThirdReadingEntityConfiguration : IEntityTypeConfiguration<RecipeDietThirdReadingEntity>
{
    public void Configure(EntityTypeBuilder<RecipeDietThirdReadingEntity> builder)
    {
        builder.ToTable("RecipeDietThirdReading", schema: "plan");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.TextSignature).IsRequired().HasMaxLength(32);
        builder.Property(e => e.Reader).IsRequired().HasMaxLength(100);
        builder.Property(e => e.ReaderVersion).IsRequired().HasMaxLength(100);
        builder.Property(e => e.Food).HasMaxLength(100);
        builder.Property(e => e.Evidence).IsRequired().HasMaxLength(255);
        builder.HasIndex(e => new { e.RecipeId, e.RestrictionTypeId }).IsUnique();
        builder.HasIndex(e => e.ImportedAt);
    }
}
