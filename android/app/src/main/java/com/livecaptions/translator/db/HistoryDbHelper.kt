package com.livecaptions.translator.db

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper

data class HistoryEntry(
    val id: Long,
    val source: String,
    val translated: String,
    val engine: String,
    val time: Long
)

class HistoryDbHelper(context: Context) :
    SQLiteOpenHelper(context, "history.db", null, 1) {

    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL(
            "CREATE TABLE history(" +
                "id INTEGER PRIMARY KEY AUTOINCREMENT," +
                "source TEXT NOT NULL," +
                "translated TEXT NOT NULL," +
                "engine TEXT NOT NULL," +
                "time INTEGER NOT NULL)"
        )
        db.execSQL("CREATE INDEX idx_history_time ON history(time DESC)")
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) {
        db.execSQL("DROP TABLE IF EXISTS history")
        onCreate(db)
    }

    fun insert(source: String, translated: String, engine: String, time: Long = System.currentTimeMillis()) {
        val cv = ContentValues().apply {
            put("source", source)
            put("translated", translated)
            put("engine", engine)
            put("time", time)
        }
        writableDatabase.insert("history", null, cv)
    }

    fun queryAll(limit: Int = 500): List<HistoryEntry> {
        val out = mutableListOf<HistoryEntry>()
        writableDatabase.rawQuery(
            "SELECT id, source, translated, engine, time FROM history ORDER BY time DESC LIMIT ?",
            arrayOf(limit.toString())
        ).use { c ->
            while (c.moveToNext()) {
                out.add(
                    HistoryEntry(
                        c.getLong(0), c.getString(1), c.getString(2),
                        c.getString(3), c.getLong(4)
                    )
                )
            }
        }
        return out
    }

    fun clearAll() {
        writableDatabase.execSQL("DELETE FROM history")
    }
}
