package com.livecaptions.translator

import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.text.format.DateUtils
import android.view.LayoutInflater
import android.view.ViewGroup
import android.widget.TextView
import android.widget.Toast
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.recyclerview.widget.LinearLayoutManager
import androidx.recyclerview.widget.RecyclerView
import com.livecaptions.translator.databinding.ActivityHistoryBinding
import com.livecaptions.translator.db.HistoryDbHelper
import com.livecaptions.translator.db.HistoryEntry
import java.io.OutputStreamWriter
import java.nio.charset.Charset

class HistoryActivity : AppCompatActivity() {

    private lateinit var binding: ActivityHistoryBinding
    private lateinit var db: HistoryDbHelper
    private var entries: List<HistoryEntry> = emptyList()

    private val adapter = object : RecyclerView.Adapter<HistoryViewHolder>() {
        override fun onCreateViewHolder(parent: ViewGroup, viewType: Int): HistoryViewHolder {
            val v = LayoutInflater.from(parent.context)
                .inflate(R.layout.item_history, parent, false)
            return HistoryViewHolder(v)
        }

        override fun getItemCount() = entries.size

        override fun onBindViewHolder(holder: HistoryViewHolder, position: Int) {
            val e = entries[position]
            holder.source.text = e.source
            holder.translated.text = e.translated
            holder.meta.text =
                "${DateUtils.formatDateTime(this@HistoryActivity, e.time, DateUtils.FORMAT_SHOW_TIME or DateUtils.FORMAT_SHOW_DATE)} · ${e.engine}"
        }
    }

    private val exportLauncher =
        registerForActivityResult(androidx.activity.result.contract.ActivityResultContracts.CreateDocument("text/csv")) { uri ->
            if (uri != null) exportTo(uri)
        }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityHistoryBinding.inflate(layoutInflater)
        setContentView(binding.root)

        db = HistoryDbHelper(this)
        binding.toolbar.setNavigationOnClickListener { finish() }
        binding.historyList.layoutManager = LinearLayoutManager(this)
        binding.historyList.adapter = adapter

        binding.toolbar.inflateMenu(R.menu.menu_history)
        binding.toolbar.setOnMenuItemClickListener { item ->
            if (item.itemId == R.id.action_clear) {
                AlertDialog.Builder(this)
                    .setTitle(R.string.clear_history)
                    .setMessage("此操作无法撤销，确定清空全部历史吗？")
                    .setPositiveButton(android.R.string.ok) { _, _ ->
                        db.clearAll()
                        reload()
                    }
                    .setNegativeButton(android.R.string.cancel, null)
                    .show()
                true
            } else false
        }

        binding.exportButton.setOnClickListener {
            exportLauncher.launch("livecaptions_history.csv")
        }

        reload()
    }

    override fun onDestroy() {
        // The helper keeps a database connection open. Without closing it
        // every visit to the history screen would leak one connection.
        if (::db.isInitialized) {
            db.close()
        }
        super.onDestroy()
    }

    private fun reload() {
        entries = db.queryAll()
        adapter.notifyDataSetChanged()
        binding.emptyView.visibility =
            if (entries.isEmpty()) android.view.View.VISIBLE else android.view.View.GONE
    }

    private fun exportTo(uri: Uri) {
        try {
            contentResolver.openOutputStream(uri)?.use { os ->
                OutputStreamWriter(os, Charset.forName("UTF-8")).use { w ->
                    // UTF-8 BOM so Excel opens Chinese text correctly.
                    //
                    // The BOM is written as an escape sequence: a literal
                    // U+FEFF inside the source file is a byte order mark
                    // in the middle of the file, which some tools strip.
                    w.write("\uFEFF")
                    w.write("time,engine,source,translated\r\n")
                    for (e in entries.asReversed()) {
                        w.write("${csv(e.timeMsString())},${csv(e.engine)},${csv(e.source)},${csv(e.translated)}\r\n")
                    }
                }
            }
            Toast.makeText(this, "已导出", Toast.LENGTH_SHORT).show()
        } catch (ex: Exception) {
            Toast.makeText(this, "导出失败: ${ex.message}", Toast.LENGTH_LONG).show()
        }
    }

    private fun csv(s: String): String {
        var v = s
        if (v.contains(',') || v.contains('"') || v.contains('\n')) {
            v = "\"" + v.replace("\"", "\"\"") + "\""
        }
        return v
    }

    private fun HistoryEntry.timeMsString(): String {
        val sdf = java.text.SimpleDateFormat("yyyy-MM-dd HH:mm:ss", java.util.Locale.US)
        return sdf.format(java.util.Date(time))
    }
}

class HistoryViewHolder(view: android.view.View) : RecyclerView.ViewHolder(view) {
    val source: TextView = view.findViewById(R.id.sourceView)
    val translated: TextView = view.findViewById(R.id.translatedView)
    val meta: TextView = view.findViewById(R.id.metaView)
}
