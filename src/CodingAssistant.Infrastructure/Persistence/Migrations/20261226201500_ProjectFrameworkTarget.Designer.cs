using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using CodingAssistant.Infrastructure.Persistence;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261226201500_ProjectFrameworkTarget")]
partial class ProjectFrameworkTarget
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        // The authoritative current model is AppDbContextModelSnapshot. This partial supplies the
        // migration identity required by EF discovery; Up/Down contain the only schema mutation.
    }
}
