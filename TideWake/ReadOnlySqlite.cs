using System.IO;
using System.Runtime.InteropServices;

namespace AI_Island.Services;

// Windows inbox SQLite. Do not create or repair databases belonging to other apps.
internal static class ReadOnlySqlite
{
    const string Library="winsqlite3.dll";
    const int ReadOnly=1,Row=100,Done=101;
    [DllImport(Library,ExactSpelling=true)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)]string path,out nint db,int flags,nint vfs);
    [DllImport(Library,ExactSpelling=true)] static extern int sqlite3_prepare_v2(nint db,[MarshalAs(UnmanagedType.LPUTF8Str)]string sql,int length,out nint stmt,nint tail);
    [DllImport(Library,ExactSpelling=true)] static extern int sqlite3_step(nint stmt);
    [DllImport(Library,ExactSpelling=true)] static extern nint sqlite3_column_text16(nint stmt,int column);
    [DllImport(Library,ExactSpelling=true)] static extern long sqlite3_column_int64(nint stmt,int column);
    [DllImport(Library,ExactSpelling=true)] static extern int sqlite3_finalize(nint stmt);
    [DllImport(Library,ExactSpelling=true)] static extern int sqlite3_close(nint db);
    [DllImport(Library,ExactSpelling=true)] static extern int sqlite3_busy_timeout(nint db,int ms);

    internal static string Text(nint stmt,int column)=>Marshal.PtrToStringUni(sqlite3_column_text16(stmt,column))??"";
    internal static long Number(nint stmt,int column)=>Math.Max(0,sqlite3_column_int64(stmt,column));
    internal static void Query(string path,string sql,Action<nint> read){
        nint db=0,stmt=0;
        try{
            if(sqlite3_open_v2(path,out db,ReadOnly,0)!=0 || sqlite3_busy_timeout(db,750)!=0 || sqlite3_prepare_v2(db,sql,-1,out stmt,0)!=0)
                throw new IOException("Usage source unavailable.");
            int result;
            while((result=sqlite3_step(stmt))==Row)read(stmt);
            if(result!=Done)throw new IOException("Incomplete usage query.");
        }finally{
            if(stmt!=0)sqlite3_finalize(stmt);
            if(db!=0)sqlite3_close(db);
        }
    }
}
