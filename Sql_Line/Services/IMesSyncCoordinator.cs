using Sql_Line.Models;

namespace Sql_Line.Services
{
    public interface IMesSyncCoordinator
    {
        void OnShapingRecordInserted(ShapingRecord record);
    }
}
