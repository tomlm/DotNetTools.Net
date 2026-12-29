# The same app inside a real terminal, tmux. Run on Linux: sh tmux.sh
cd "$(dirname "$0")"; L=$(mktemp); T="tmux -L fauxole"
$T new-session -d -x 90 -y 24 "dotnet out/app/ConsoloniaText.dll ansi $L; echo finished; stty -a | grep -o -- '-\?icanon\|-\?echo '; sleep 9"
sleep 4; $T send-keys Tab; $T send-keys -l 'hi there'; $T send-keys Left Left BSpace; sleep 1
$T capture-pane -p | grep -v '^ *$'
$T send-keys Escape; sleep .3; $T resize-window -x 70 -y 20; sleep 1; $T send-keys M-e; sleep 2
$T capture-pane -p | grep -v '^ *$'; grep -v 'key up' "$L"; $T kill-server
