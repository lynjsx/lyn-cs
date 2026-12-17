#!/bin/bash
# usage: srv.sh start|stop [port] [extra args]
D=/private/tmp/claude-501/s/977337805110/scratchpad/doc-challenge
PORT=${2:-9270}
case "$1" in
 start)
  shift 2
  (cd $D/lyn-cs-app && nohup $D/lyn-cs-wt/bin/lyncs serve --dir . --port $PORT "$@" > $D/cs-serve-$PORT.log 2>&1 &)
  for i in $(seq 1 60); do curl -s -o /dev/null http://127.0.0.1:$PORT/_lyn/health && break; sleep 0.5; done
  echo started $PORT ;;
 stop)
  pid=$(lsof -nP -iTCP:$PORT -sTCP:LISTEN -t); [ -n "$pid" ] && kill $pid; sleep 1; echo stopped $PORT $pid ;;
esac
