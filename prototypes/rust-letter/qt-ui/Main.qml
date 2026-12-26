import QtQuick
import QtQuick.Window
import Letter.Preview

Window {
    id: root
    MailAgent {
        id: agent
    }
    property var model: JSON.parse(agent.dispatch("init"))
    readonly property var cfg: model.config
    readonly property var mail: model.current
    readonly property bool night: model.dark
    readonly property bool slim: width < 1110
    readonly property int sideW: slim ? 72 : 220
    readonly property int listW: model.compact ? Math.min(474, Math.max(284, width - sideW - 536)) : width < 1010
                                                 ? 270 : width < 1210 ? 310 : 354
    readonly property color side: night ? "#191d1a" : "#f5f5ef"
    readonly property color middle: night ? "#1d211f" : "#fcfbf8"
    readonly property color paper: night ? "#202421" : "#fffefa"
    readonly property color ink: night ? "#f2efe7" : "#222720"
    readonly property color dim: night ? "#afb8ae" : "#68716a"
    readonly property color faint: night ? "#8e9b90" : "#737d73"
    readonly property color line: night ? "#353e36" : "#e3e5dd"
    readonly property color accent: night ? "#b4d6ae" : "#25553c"
    readonly property color tint: night ? "#334838" : "#e5eee2"
    readonly property color rowOn: night ? "#303d33" : "#eaf0e6"
    readonly property color hover: night ? "#292f2a" : "#edefe9"
    readonly property color unread: night ? "#a3cff2" : "#1b5e85"
    readonly property string tone: night ? "dark" : "ink"
    readonly property string green: night ? "mint" : "green"
    readonly property string gold: night ? "goldDark" : "gold"
    FontLoader {
        id: reg
        source: cfg.url + "fonts/inter-400.ttf"
    }
    FontLoader {
        id: sem
        source: cfg.url + "fonts/inter-600.ttf"
    }
    FontLoader {
        id: ser
        source: cfg.url + "fonts/newsreader-500.ttf"
    }
    function icon(name, kind) {
        return cfg.url + "icons/" + (kind || tone) + "/" + name + ".svg";
    }
    function act(s) {
        if (cfg.folder.length)
            pendingPaint = true;
        let prev = model.current.id;
        model = JSON.parse(agent.dispatch(s));
        if (prev !== mail.id)
            reader.contentY = 0;
        if (s.startsWith("folder:") || s === "reset" || s.startsWith("search:") || s === "unread") {
            list.contentY = 0;
        }
        if (s.startsWith("folder:") || s === "reset" || s.startsWith("save:"))
            search.text = "";
        if (s === "compose" || s === "reply") {
            composeTo.text = model.reply ? mail.from : "";
            composeSubject.text = model.reply ? "Re: " + mail.subject : "";
            body.text = "";
            if (model.reply)
                body.forceActiveFocus();
            else
                composeTo.forceActiveFocus();
        }
        if (s === "next" || s === "prev" || s === "compact")
            Qt.callLater(reveal);
        if (!model.editor && !model.zoom && !s.startsWith("search:"))
            search.focus = false;
    }
    function reveal() {
        let chosen = mailRows.itemAt(model.position - 1);
        if (chosen) {
            if (chosen.y < list.contentY)
                list.contentY = chosen.y;
            else if (chosen.y + chosen.height > list.contentY + list.height)
                list.contentY = chosen.y + chosen.height - list.height;
        }
    }
    width: cfg.width
    height: cfg.height
    minimumWidth: 840
    minimumHeight: 632
    x: Math.max(0, (Screen.width - cfg.width) / 2)
    y: Math.max(0, (Screen.height - cfg.height) / 2 - 24)
    visible: true
    color: paper
    title: "Letter   ·   Rust + Qt"
    component L: Text {
        font.family: reg.name
        font.pixelSize: 14
        color: root.ink
        verticalAlignment: Text.AlignVCenter
        textFormat: Text.PlainText
        renderType: Text.NativeRendering
        elide: Text.ElideRight
        maximumLineCount: 1
    }
    component Icon: Image {
        property string glyph: "inbox"
        property string hue: root.tone
        width: 18
        height: width
        sourceSize: Qt.size(width * 2, height * 2)
        smooth: true
        source: root.icon(glyph, hue)
    }
    component Tool: Rectangle {
        id: tool
        property string glyph: "star"
        property string hue: root.tone
        property string action: ""
        property string hint: ""
        property int size: 18
        property bool active: false
        signal clicked
        width: 34
        height: 34
        radius: 7
        opacity: enabled ? 1 : 0.33
        color: tap.containsMouse ? root.hover : active ? root.tint : "transparent"
        Icon {
            anchors.centerIn: parent
            glyph: tool.glyph
            hue: tool.hue
            width: tool.size
        }
        Accessible.role: Accessible.Button
        Accessible.name: hint
        Accessible.onPressAction: tool.clicked()
        MouseArea {
            id: tap
            anchors.fill: parent
            hoverEnabled: true
            cursorShape: Qt.PointingHandCursor
            onClicked: {
                if (tool.action.length)
                    root.act(tool.action);
                tool.clicked();
            }
        }
    }
    component Rule: Rectangle {
        height: 1
        color: root.line
    }
    component Section: L {
        font.pixelSize: 11
        font.family: sem.name
        color: root.faint
        font.letterSpacing: 1.15
    }
    component SideRow: Rectangle {
        id: sr
        required property string label
        required property string glyph
        required property int slot
        readonly property bool active: root.model.folder === slot
        x: 14
        width: root.sideW - 28
        height: 39
        radius: 8
        color: active ? root.tint : (hot.containsMouse ? root.hover : "transparent")
        Icon {
            x: root.slim ? 13 : 14
            anchors.verticalCenter: parent.verticalCenter
            glyph: sr.glyph
            hue: sr.active ? root.green : root.tone
        }
        L {
            x: 44
            height: parent.height
            width: parent.width - 80
            visible: !root.slim
            text: sr.label
            color: sr.active ? root.accent : root.ink
            font.family: sr.active ? sem.name : reg.name
        }
        L {
            x: parent.width - 43
            height: parent.height
            width: 28
            text: root.model.counts[sr.slot] || ""
            font.family: sem.name
            font.pixelSize: 13
            horizontalAlignment: Text.AlignRight
            color: sr.active ? root.accent : root.dim
            visible: !root.slim
        }
        MouseArea {
            id: hot
            anchors.fill: parent
            hoverEnabled: true
            cursorShape: Qt.PointingHandCursor
            onClicked: root.act("folder:" + sr.slot)
        }
    }
    Rectangle {
        anchors.fill: parent
        color: root.paper
    }
    Rectangle {
        id: sidebar
        width: root.sideW
        height: parent.height
        color: root.side
        Icon {
            x: root.slim ? 23 : 26
            y: 26
            width: 26
            glyph: "logo"
            hue: root.green
        }
        L {
            x: 62
            y: 21
            width: 135
            height: 39
            text: "Letter"
            font.pixelSize: 31
            font.family: ser.name
            color: root.accent
            visible: !root.slim
        }
        Rectangle {
            x: root.slim ? 14 : 18
            y: 84
            width: root.sideW - 2 * x
            height: 43
            radius: 8
            color: composeClick.containsMouse ? "#376a4b" : "#28533d"
            Icon {
                x: root.slim ? 13 : 44
                y: 12
                width: 18
                glyph: "compose"
                hue: "white"
            }
            L {
                x: 72
                height: parent.height
                width: 105
                color: "white"
                font.family: sem.name
                text: "Compose"
                visible: !root.slim
            }
            MouseArea {
                id: composeClick
                anchors.fill: parent
                hoverEnabled: true
                cursorShape: Qt.PointingHandCursor
                onClicked: root.act("compose")
            }
        }
        Section {
            x: 27
            y: 154
            height: 20
            width: 160
            text: "MAILBOXES"
            visible: !root.slim
        }
        Column {
            y: 184
            spacing: 3
            width: root.sideW
            SideRow {
                label: "Inbox"
                glyph: "inbox"
                slot: 0
            }
            SideRow {
                label: "Starred"
                glyph: "star"
                slot: 1
            }
            SideRow {
                label: "Sent"
                glyph: "sent"
                slot: 2
            }
            SideRow {
                label: "Drafts"
                glyph: "draft"
                slot: 3
            }
            SideRow {
                label: "Archive"
                glyph: "archive"
                slot: 4
            }
            SideRow {
                label: "Trash"
                glyph: "trash"
                slot: 5
            }
        }
        Rule {
            x: 22
            y: 454
            width: parent.width - 44
            visible: root.height >= 672
        }
        Section {
            x: 27
            y: root.height < 672 ? 448 : 476
            height: 20
            width: 170
            text: "FOLDERS"
            visible: !root.slim && root.height >= 610
        }
        SideRow {
            label: "Travel"
            glyph: "folder"
            slot: 6
            y: root.height < 672 ? 466 : 505
            visible: root.height >= 610
        }
        SideRow {
            label: "Receipts"
            glyph: "folder"
            slot: 7
            y: root.height < 672 ? 506 : 547
            visible: root.height >= 610
        }
        Rule {
            x: 20
            y: parent.height - 81
            width: parent.width - 40
            visible: root.height >= 672
        }
        Rectangle {
            x: 20
            y: parent.height - 59
            width: 36
            height: 36
            radius: 18
            color: root.tint
            visible: !root.slim
            L {
                anchors.fill: parent
                text: "AM"
                font.family: sem.name
                font.pixelSize: 13
                horizontalAlignment: Text.AlignHCenter
                color: root.accent
            }
        }
        L {
            x: 66
            y: parent.height - 61
            height: 22
            width: 104
            text: "Alex Morgan"
            font.pixelSize: 13
            font.family: sem.name
            visible: !root.slim
        }
        L {
            x: 66
            y: parent.height - 40
            height: 18
            width: 100
            text: "Personal"
            font.pixelSize: 12
            color: root.dim
            visible: !root.slim
        }
        Tool {
            x: root.slim ? 19 : parent.width - 49
            y: parent.height - 58
            glyph: root.night ? "sun" : "moon"
            action: "dark"
            hint: "Change theme"
        }
        Rectangle {
            x: parent.width - 1
            width: 1
            height: parent.height
            color: root.line
        }
    }

    component ScrollMark: Rectangle {
        required property Flickable view
        x: view.width - 5
        width: 3
        radius: 2
        y: Math.max(0, view.visibleArea.yPosition * view.height)
        height: Math.max(24, view.height * view.visibleArea.heightRatio)
        color: root.dim
        visible: view.contentHeight > view.height
        opacity: view.moving ? 0.42 : 0.15
    }
    Rectangle {
        id: mailbox
        x: root.sideW
        visible: !root.model.focus
        width: root.listW
        height: parent.height
        color: root.middle
        L {
            x: 22
            y: 21
            height: 40
            width: parent.width - 120
            text: root.model.title
            font.pixelSize: 31
            font.family: ser.name
        }
        Tool {
            x: parent.width - 86
            y: 22
            glyph: root.model.compact ? "roomy" : "compact"
            hint: "Change density"
            action: "compact"
            active: root.model.compact
        }
        Tool {
            x: parent.width - 48
            y: 22
            glyph: "filter"
            hint: "Show unread only"
            action: "unread"
            active: root.model.unread_only
            hue: active ? root.green : root.tone
        }
        Rectangle {
            x: 18
            y: 84
            width: parent.width - 36
            height: 40
            radius: 8
            color: root.paper
            border.color: search.activeFocus ? root.accent : root.line
            Icon {
                x: 12
                y: 11
                glyph: "search"
                width: 17
            }
            L {
                x: 38
                width: parent.width - 57
                height: parent.height
                font.pixelSize: 13
                text: "Search mail"
                visible: !search.text.length
                color: root.faint
            }
            TextInput {
                id: search
                x: 38
                width: parent.width - 72
                height: parent.height
                font.family: reg.name
                font.pixelSize: 13
                clip: true
                verticalAlignment: TextInput.AlignVCenter
                selectByMouse: true
                color: root.ink
                onTextEdited: root.act("search:" + text)
                Keys.onEscapePressed: {
                    text = "";
                    root.act("search:");
                    focus = false;
                }
                Keys.onReturnPressed: focus = false
            }
            Tool {
                x: parent.width - 32
                y: 6
                width: 28
                height: 28
                glyph: "close"
                size: 15
                visible: search.text.length > 0
                hint: "Clear"
                onClicked: {
                    search.text = "";
                    root.act("search:");
                }
            }
        }
        Item {
            y: 138
            height: parent.height - y
            width: parent.width
            Flickable {
                id: list
                anchors.fill: parent
                contentWidth: width
                contentHeight: letters.height + 10
                clip: true
                boundsBehavior: Flickable.StopAtBounds
                flickableDirection: Flickable.VerticalFlick
                Column {
                    id: letters
                    width: parent.width
                    Repeater {
                        id: mailRows
                        model: root.model.rows
                        delegate: Item {
                            id: entry
                            required property var modelData
                            readonly property bool chosen: root.mail.id === modelData.id
                            readonly property bool dense: root.model.compact
                            readonly property bool fresh: modelData.unread
                            readonly property int offset: modelData.heading ? 36 : 0
                            readonly property int gutter: dense ? 20 : 24
                            width: letters.width
                            height: offset + (dense ? 46 : 98)
                            Section {
                                x: 22
                                y: 4
                                height: 24
                                width: 150
                                text: entry.modelData.heading.toUpperCase()
                                visible: entry.offset > 0
                            }
                            Rectangle {
                                id: tile
                                x: 9
                                y: entry.offset
                                width: parent.width - 18
                                height: parent.height - y - (entry.dense ? 3 : 5)
                                radius: 9
                                color: entry.chosen ? root.rowOn : rowClick.containsMouse ? root.hover :
                                                                                            "transparent"
                                Rectangle {
                                    x: 9
                                    y: entry.dense ? 18 : 19
                                    width: 6
                                    height: 6
                                    radius: 3
                                    color: root.unread
                                    visible: entry.fresh
                                }
                                L {
                                    id: stamp
                                    x: parent.width - 77
                                    y: entry.dense ? 0 : 10
                                    width: 62
                                    height: entry.dense ? parent.height : 24
                                    text: entry.modelData.date
                                    font.pixelSize: 11
                                    color: entry.fresh ? root.unread : root.dim
                                    horizontalAlignment: Text.AlignRight
                                }
                                Icon {
                                    id: smallStar
                                    x: stamp.x + stamp.width - stamp.implicitWidth - 23
                                    y: 15
                                    width: 13
                                    glyph: "star"
                                    hue: root.gold
                                    visible: entry.modelData.starred && !entry.dense
                                }
                                L {
                                    id: who
                                    x: entry.gutter
                                    y: entry.dense ? 0 : 10
                                    height: entry.dense ? parent.height : 24
                                    width: entry.dense ? Math.round(parent.width * 0.28) : (smallStar.visible
                                                                                            ? smallStar.x - 9 :
                                                                                              stamp.x) - x
                                    text: entry.modelData.sender
                                    color: entry.fresh ? root.unread : root.ink
                                    font.family: sem.name
                                    font.pixelSize: entry.dense ? 13 : 14
                                }
                                L {
                                    x: entry.dense ? who.x + who.width + 10 : entry.gutter
                                    y: entry.dense ? 2 : 35
                                    width: (entry.dense ? stamp.x + stamp.width - stamp.implicitWidth - 12 :
                                                          parent.width - 14) - x
                                    height: entry.dense ? parent.height : 25
                                    text: entry.modelData.subject
                                    font.family: ser.name
                                    font.pixelSize: entry.dense ? 17 : 19
                                    color: entry.fresh ? root.unread : root.ink
                                }
                                L {
                                    x: entry.gutter
                                    y: 59
                                    height: 22
                                    width: parent.width - x - 16
                                    text: entry.modelData.preview
                                    font.pixelSize: 13
                                    color: root.dim
                                    visible: !entry.dense
                                }
                                MouseArea {
                                    id: rowClick
                                    anchors.fill: parent
                                    hoverEnabled: true
                                    cursorShape: Qt.PointingHandCursor
                                    onClicked: {
                                        search.focus = false;
                                        root.act("open:" + entry.modelData.id);
                                    }
                                }
                            }
                        }
                    }
                }
            }
            ScrollMark {
                view: list
            }
            L {
                visible: root.model.total === 0
                x: 12
                y: 40
                width: parent.width - 24
                height: 30
                horizontalAlignment: Text.AlignHCenter
                text: "No messages"
                color: root.dim
            }
        }
        Rectangle {
            x: parent.width - 1
            width: 1
            height: parent.height
            color: root.line
        }
    }

    function letterHtml(w) {
        let photo = Math.min(w, 560), ring = Math.min(54, Math.floor(w / 7) - 8);
        let src = mail.body.replace('width="560" height="315"', 'width="' + photo + '" height="' + Math.round(photo
                                                                                                              * 9 / 16)
                                    + '"').replace(/width="54" height="54"/g, 'width="' + ring + '" height="'
                                                   + ring + '"');
        src = src.replace(/<h1>(.*?)<\/h1>/g, '<p class="headline">$1</p>');
        let css = "body{color:" + ink + ";font-family:'" + reg.name + "';font-size:16px}"
            + "p{margin:0 0 16px 0;line-height:132%}" + "p.kicker{font-family:'" + sem.name
            + "';font-size:11px;line-height:150%;letter-spacing:1.3px;color:" + accent + ";margin:0 0 12px 0}"
            + "p.headline{font-family:'" + ser.name + "';font-weight:normal;line-height:110%;font-size:" + (w < 470
                                                                                                            ? 31 : 37)
            + "px;margin:0 0 15px 0}" + "p.photo{line-height:100%;margin:0 0 20px 0}" + "a{font-family:'"
            + sem.name + "';font-size:14px;text-decoration:none;color:" + accent + "}"
            + "td[align=center]{font-size:13px;color:" + dim + ";line-height:108%;padding:0}"
            + "table{margin-top:14px;margin-bottom:27px}" + "p.stat{font-family:'" + ser.name
            + "';font-size:38px;line-height:115%;margin:0}" + "p.caption{font-size:14px;color:" + dim
            + ";margin:0 0 22px 0}";
        return "<html><head><style>" + css + "</style></head>" + src + "</html>";
    }
    Rectangle {
        id: pane
        color: root.paper
        x: root.sideW + (root.model.focus ? 0 : root.listW)
        width: parent.width - x
        height: parent.height
        readonly property int inset: width < 620 ? 24 : 42
        readonly property int bar: width < 600 ? 18 : 30
        visible: root.model.total > 0
        Tool {
            x: pane.bar
            y: 16
            glyph: root.model.folder === 4 ? "inbox" : "archive"
            hint: "Archive or restore"
            action: "archive"
        }
        Tool {
            x: pane.bar + 40
            y: 16
            glyph: root.model.folder === 5 ? "inbox" : "trash"
            hint: "Trash or restore"
            action: "trash"
        }
        Rectangle {
            x: pane.bar + 85
            y: 22
            width: 1
            height: 22
            color: root.line
        }
        Tool {
            x: pane.bar + 98
            y: 16
            glyph: root.mail.unread ? "read" : "unread"
            hint: "Toggle unread"
            action: "read"
        }
        Tool {
            x: pane.bar + 138
            y: 16
            glyph: "star"
            hint: "Toggle star"
            action: "star"
            hue: root.mail.starred ? root.gold : root.tone
        }
        Tool {
            x: pane.bar + 178
            y: 16
            glyph: "menu"
            hint: "Toggle list"
            action: "focus"
            active: root.model.focus
        }
        L {
            x: parent.width - pane.bar - 165
            y: 16
            width: 78
            height: 34
            color: root.dim
            font.pixelSize: 13
            horizontalAlignment: Text.AlignRight
            text: root.model.position + " of " + root.model.total
        }
        Tool {
            x: parent.width - pane.bar - 72
            y: 16
            glyph: "left"
            hint: "Previous"
            action: "prev"
            enabled: root.model.position > 1
        }
        Tool {
            x: parent.width - pane.bar - 32
            y: 16
            glyph: "right"
            hint: "Next"
            action: "next"
            enabled: root.model.position < root.model.total
        }
        Rule {
            y: 65
            width: parent.width
        }
        Item {
            width: parent.width
            y: 66
            height: parent.height - y
            Flickable {
                id: reader
                anchors.fill: parent
                clip: true
                contentWidth: width
                contentHeight: Math.max(height, rich.y + rich.height + 46)
                boundsBehavior: Flickable.StopAtBounds
                flickableDirection: Flickable.VerticalFlick
                Item {
                    id: head
                    width: Math.min(940, parent.width - 2 * pane.inset)
                    x: Math.round((parent.width - width) / 2)
                    height: 166
                    L {
                        width: parent.width
                        y: 28
                        height: 49
                        text: root.mail.subject
                        font.family: ser.name
                        font.pixelSize: pane.width < 580 ? 30 : 36
                    }
                    Rectangle {
                        y: 91
                        width: 42
                        height: 42
                        radius: 21
                        color: root.tint
                        L {
                            anchors.fill: parent
                            horizontalAlignment: Text.AlignHCenter
                            text: root.mail.initials
                            font.family: sem.name
                            color: root.accent
                        }
                    }
                    L {
                        x: 55
                        y: 88
                        width: parent.width - 240
                        height: 24
                        text: root.mail.sender
                        font.family: sem.name
                        font.pixelSize: 15
                    }
                    L {
                        x: 55
                        y: 112
                        width: parent.width - 240
                        height: 22
                        text: root.model.folder === 2 || root.model.folder === 3 ? "from me" : "to me"
                        font.pixelSize: 13
                        color: root.dim
                    }
                    L {
                        x: parent.width - 202
                        y: 91
                        width: 148
                        height: 42
                        text: root.mail.stamp
                        font.pixelSize: 13
                        color: root.dim
                        horizontalAlignment: Text.AlignRight
                    }
                    Tool {
                        x: parent.width - 34
                        y: 95
                        glyph: "reply"
                        hint: "Reply"
                        action: "reply"
                        size: 19
                    }
                    Rule {
                        width: parent.width
                        y: 164
                    }
                }
                MailDocument {
                    id: rich
                    width: Math.min(560, head.width)
                    x: Math.round((parent.width - width) / 2)
                    y: head.height + 39
                    baseUrl: root.cfg.url
                    html: root.letterHtml(width)
                    MouseArea {
                        anchors.fill: parent
                        hoverEnabled: true
                        cursorShape: rich.hasPreview(mouseX, mouseY) ? Qt.PointingHandCursor : Qt.ArrowCursor
                        onClicked: mouse => {
                            if (rich.hasPreview(mouse.x, mouse.y))
                                root.act("zoom");
                        }
                    }
                }
            }
            ScrollMark {
                view: reader
            }
        }
    }
    L {
        x: pane.x
        width: pane.width
        height: parent.height
        horizontalAlignment: Text.AlignHCenter
        visible: root.model.total === 0
        text: root.model.query.length ? "No mail matches your search" : "Nothing here yet"
        font.family: ser.name
        font.pixelSize: 26
        color: root.dim
    }
    Rectangle {
        anchors.fill: parent
        color: "#cc101811"
        visible: root.model.zoom
        MouseArea {
            anchors.fill: parent
            onClicked: root.act("cancel")
        }
        Image {
            width: Math.min(parent.width - 96, 1184, (parent.height - 130) * 16 / 9)
            height: width * 9 / 16
            anchors.centerIn: parent
            source: parent.visible ? root.cfg.url + "valley.jpg" : ""
        }
        Tool {
            x: parent.width - 56
            y: 17
            glyph: "close"
            action: "cancel"
            hue: "white"
            hint: "Close poster"
        }
        L {
            y: parent.height - 55
            width: parent.width
            height: 32
            text: "Film poster   ·   Offline preview"
            horizontalAlignment: Text.AlignHCenter
            color: "white"
        }
    }

    Rectangle {
        anchors.fill: parent
        color: "#66172218"
        visible: root.model.editor
        MouseArea {
            anchors.fill: parent
        }
        Rectangle {
            anchors.centerIn: parent
            width: Math.min(610, parent.width - 100)
            height: Math.min(500, parent.height - 120)
            color: root.paper
            radius: 14
            L {
                x: 28
                y: 21
                height: 40
                width: parent.width - 85
                font.family: ser.name
                font.pixelSize: 26
                text: root.model.reply ? "Reply" : "New message"
            }
            Tool {
                x: parent.width - 56
                y: 22
                glyph: "close"
                hint: "Discard"
                action: "cancel"
            }
            L {
                x: 28
                y: 72
                height: 43
                width: 72
                color: root.dim
                text: "To"
            }
            TextInput {
                id: composeTo
                x: 104
                y: 72
                width: parent.width - 138
                height: 43
                clip: true
                selectByMouse: true
                font.family: reg.name
                font.pixelSize: 14
                color: root.ink
                verticalAlignment: TextInput.AlignVCenter
                KeyNavigation.tab: composeSubject
            }
            Rule {
                x: 28
                y: 115
                width: parent.width - 56
            }
            L {
                x: 28
                y: 116
                height: 43
                width: 72
                color: root.dim
                text: "Subject"
            }
            TextInput {
                id: composeSubject
                x: 104
                y: 116
                width: parent.width - 138
                height: 43
                clip: true
                selectByMouse: true
                font.family: reg.name
                font.pixelSize: 14
                color: root.ink
                verticalAlignment: TextInput.AlignVCenter
                KeyNavigation.tab: body
            }
            Rule {
                x: 28
                y: 159
                width: parent.width - 56
            }
            Flickable {
                x: 28
                y: 180
                width: parent.width - 56
                height: parent.height - 268
                clip: true
                contentWidth: width
                contentHeight: body.height
                function follow(y, h) {
                    if (y < contentY)
                        contentY = y;
                    else if (y + h > contentY + height)
                        contentY = y + h - height;
                }
                TextEdit {
                    id: body
                    width: parent.width
                    wrapMode: TextEdit.Wrap
                    selectByMouse: true
                    font.family: reg.name
                    font.pixelSize: 15
                    color: root.ink
                    textFormat: TextEdit.PlainText
                    onCursorRectangleChanged: parent.parent.follow(cursorRectangle.y, cursorRectangle.height)
                }
            }
            L {
                x: 28
                y: parent.height - 65
                height: 40
                width: parent.width - 205
                text: "Drafts last until you close this demo."
                color: root.dim
                font.pixelSize: 12
            }
            Rectangle {
                x: parent.width - 149
                y: parent.height - 65
                width: 121
                height: 40
                radius: 8
                color: "#28533d"
                L {
                    anchors.fill: parent
                    text: "Save draft"
                    color: "white"
                    horizontalAlignment: Text.AlignHCenter
                    font.family: sem.name
                }
                MouseArea {
                    anchors.fill: parent
                    cursorShape: Qt.PointingHandCursor
                    onClicked: root.act("save:" + composeTo.text + "\n" + composeSubject.text + "\n" + body.text)
                }
            }
        }
    }
    readonly property bool browse: !root.model.editor && !root.model.zoom && !search.activeFocus
    Shortcut {
        sequence: "Ctrl+N"
        enabled: root.browse
        onActivated: root.act("compose")
    }
    Shortcut {
        sequence: "Ctrl+F"
        enabled: root.browse
        onActivated: {
            if (root.model.focus)
                root.act("focus");
            search.forceActiveFocus();
            search.selectAll();
        }
    }
    Shortcut {
        sequence: "J"
        enabled: root.browse
        onActivated: root.act("next")
    }
    Shortcut {
        sequence: "K"
        enabled: root.browse
        onActivated: root.act("prev")
    }
    Shortcut {
        sequence: "S"
        enabled: root.browse
        onActivated: root.act("star")
    }
    Shortcut {
        sequence: "C"
        enabled: root.browse
        onActivated: root.act("compact")
    }
    Shortcut {
        sequence: "Escape"
        enabled: root.model.editor || root.model.zoom || root.model.focus
        onActivated: root.act(root.model.editor || root.model.zoom ? "cancel" : "focus")
    }
    Component.onCompleted: if (root.model.position > 1)
                               Qt.callLater(reveal)
    property bool pendingPaint: true
    onFrameSwapped: if (pendingPaint) {
                        pendingPaint = false;
                        Qt.callLater(function () {
                            agent.stage();
                        });
                    }
    Timer {
        running: root.cfg.capture.length > 0
        interval: 400
        onTriggered: root.contentItem.grabToImage(function (img) {
            if (!img.saveToFile(root.cfg.capture))
                console.warn("Could not save capture");
            Qt.quit();
        })
    }
    Timer {
        running: root.cfg.bench
        interval: 120000
        onTriggered: Qt.quit()
    }
}
