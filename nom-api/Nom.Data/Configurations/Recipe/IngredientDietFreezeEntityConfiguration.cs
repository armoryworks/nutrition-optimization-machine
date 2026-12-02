using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nom.Data.Recipe;

namespace Nom.Data.Configurations.Recipe;

public class IngredientDietFreezeEntityConfiguration : IEntityTypeConfiguration<IngredientDietFreezeEntity>
{
    public void Configure(EntityTypeBuilder<IngredientDietFreezeEntity> builder)
    {
        builder.ToTable("IngredientDietFreeze", schema: "recipe");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedOnAdd();

        builder.Property(e => e.Kind).IsRequired().HasMaxLength(16);
        builder.Property(e => e.SourceContext).HasMaxLength(2047);
        builder.Property(e => e.AsName).HasMaxLength(511);
        builder.Property(e => e.Reading).IsRequired();

        builder.HasOne<IngredientEntity>()
            .WithMany()
            .HasForeignKey(e => e.IngredientId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(e => e.IngredientId);
    }
}
