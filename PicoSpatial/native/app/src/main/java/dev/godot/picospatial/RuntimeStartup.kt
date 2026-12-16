package dev.godot.picospatial

/** The window, not the engine being watched, owns the startup deadline. */
internal class RuntimeStartup(private val expectsModel: Boolean) {
    enum class Stage(val label: String, val timeoutMs: Long) {
        ENGINE("启动脚本引擎", 15_000),
        TERRAIN("生成首个生态盒", 30_000),
        MODEL("载入生态盒模型", 20_000),
        CONFIRM("确认模型切换", 8_000),
        PLAYING("运行生态盒", 0),
    }

    var stage = Stage.ENGINE
        private set
    var compatibility = false
        private set

    fun advance(next: Stage): Boolean {
        if (stage >= next) return false
        stage = if (expectsModel) next else Stage.PLAYING
        return true
    }

    fun retry(): Boolean {
        if (compatibility || stage == Stage.PLAYING) return false
        compatibility = true
        stage = Stage.ENGINE
        return true
    }
}
