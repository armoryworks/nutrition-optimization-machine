using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nom.Data.Recipe;

namespace Nom.Data.Configurations.Recipe;

public class RecipeSoundnessEntityConfiguration : IEntityTypeConfiguration<RecipeSoundnessEntity>
{
    public void Configure(EntityTypeBuilder<RecipeSoundnessEntity> builder)
    {
        builder.ToTable("RecipeSoundness", schema: "recipe");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedOnAdd();

        builder.Property(e => e.Verdict).IsRequired().HasMaxLength(16);
        builder.Property(e => e.ClassKey).HasMaxLength(64);
        builder.Property(e => e.ClassMatch).HasMaxLength(255);
        builder.Property(e => e.Reasons).IsRequired().HasMaxLength(255);
        builder.Property(e => e.Evidence).IsRequired().HasMaxLength(3000);
        builder.Property(e => e.NotCheckable).HasMaxLength(32);
        builder.Property(e => e.RuleVersion).IsRequired().HasMaxLength(128);

        builder.HasIndex(e => e.RecipeId).IsUnique();
        builder.HasIndex(e => new { e.Verdict, e.ClassKey });
    }
}
