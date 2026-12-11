set -e
apk add -q ffmpeg
cd /out
ffprobe -v error -show_entries stream=avg_frame_rate,width,height -of csv=p=0 /in/bbb1080.mp4
I="-stream_loop 8 -i /in/bbb1080.mp4 -f lavfi -i sine=frequency=440:sample_rate=48000 -t 40 -map 0:v -map 1:a -pix_fmt yuv420p"
e(){ ffmpeg -nostdin -v error -y $I -vf "$2" -c:v libvpx-vp9 -b:v $3 -deadline realtime -cpu-used 6 -row-mt 1 -tile-columns 2 -threads 8 -c:a libopus -b:a 96k $1.webm; }
e vp9-360p30 "scale=-2:360,fps=30" 700k
e vp9-720p30 "scale=-2:720,fps=30" 2000k
e vp9-720p60 "setpts=0.5*PTS,scale=-2:720,fps=60" 3000k
e vp9-1080p30 "fps=30" 4000k
e vp9-1080p60 "setpts=0.5*PTS,fps=60" 6000k
for f in *.webm; do echo "$f $(stat -c %s $f) $(ffprobe -v error -show_entries stream=codec_name,width,height,avg_frame_rate -of csv=p=0 $f | tr '\n' ' ')"; done
