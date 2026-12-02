using LegendsTeamVN.BadmintonClub.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LegendsTeamVN.BadmintonClub.Persistence.Configurations;

public sealed class ClubBankOutflowConfiguration : IEntityTypeConfiguration<ClubBankOutflow>
{
    public void Configure(EntityTypeBuilder<ClubBankOutflow> builder)
    {
        builder.ToTable("club_bank_outflow");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => new { x.GroupId, x.Code }).IsUnique();
        builder.HasIndex(x => new { x.GroupId, x.RequestId }).IsUnique();
        builder.HasIndex(x => x.LedgerId).IsUnique();
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.Category).HasConversion<string>().HasMaxLength(50);
        builder.Property(x => x.Code).HasMaxLength(22);
        builder.Property(x => x.RecipientBank).HasMaxLength(80);
        builder.Property(x => x.RecipientAccount).HasMaxLength(34);
        builder.Property(x => x.RecipientName).HasMaxLength(100);
        builder.Property(x => x.Description).HasMaxLength(1000);
        builder.Property(x => x.ReportedReference).HasMaxLength(100);
        builder.HasOne<ClubGroup>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GroupBankAccount>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GroupLedger>().WithMany().HasForeignKey(x => x.LedgerId).OnDelete(DeleteBehavior.Restrict);
    }
}
