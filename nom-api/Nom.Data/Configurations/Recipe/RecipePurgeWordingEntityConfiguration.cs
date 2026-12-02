using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nom.Data.Recipe;

namespace Nom.Data.Configurations.Recipe;

public class RecipePurgeWordingEntityConfiguration : IEntityTypeConfiguration<RecipePurgeWordingEntity>
{
    public void Configure(EntityTypeBuilder<RecipePurgeWordingEntity> builder)
    {
        builder.ToTable("RecipePurgeWording", schema: "recipe");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedOnAdd();

        builder.Property(e => e.KeyHash).IsRequired().HasMaxLength(64);
        builder.Property(e => e.Kind).IsRequired().HasMaxLength(16);

        builder.HasIndex(e => e.KeyHash).IsUnique();
    }
}
