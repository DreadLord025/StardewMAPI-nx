#include <_ansi.h>
#include <errno.h>
#include <pthread.h>
#include <unistd.h>
#include <reent.h>

/*
 * StardewMAPI-nx: newlib has no positional FS entry, so pread/pwrite are
 * emulated with lseek + read/write + lseek back. Serialise the whole sequence
 * with one process-wide mutex so concurrent pread/pwrite calls on the same
 * (or another) descriptor cannot observe or clobber each other's file offset.
 * ponytail: a single global lock (not per-fd) also covers newlib descriptors
 * that cannot be identified portably; upgrade path: per-fd locks keyed by the
 * fsdev file handle if contention shows up in profiles.
 */
/* newlib's PTHREAD_MUTEX_INITIALIZER is not a valid static constant expression under
 * -Wpedantic; the all-zero pthread_mutex_t is the same initialiser newlib itself uses. */
static pthread_mutex_t positional_io_mutex;

ssize_t
_pwrite_r (struct _reent *rptr,
     int fd,
     const void *buf,
     size_t n,
     off_t off)
{
  off_t cur_pos;
  _READ_WRITE_RETURN_TYPE num_written;

  pthread_mutex_lock(&positional_io_mutex);

  if ((cur_pos = _lseek_r (rptr, fd, 0, SEEK_CUR)) == (off_t)-1)
  {
    pthread_mutex_unlock(&positional_io_mutex);
    return -1;
  }

  if (_lseek_r (rptr, fd, off, SEEK_SET) == (off_t)-1)
  {
    int saved = errno;
    (void)_lseek_r (rptr, fd, cur_pos, SEEK_SET);
    errno = saved;
    pthread_mutex_unlock(&positional_io_mutex);
    return -1;
  }

  num_written = _write_r (rptr, fd, buf, n);
  {
    int saved = errno;
    /* A failed seek-back must not turn a completed write into an error that
       makes the caller retry the same positional write. */
    (void)_lseek_r (rptr, fd, cur_pos, SEEK_SET);
    errno = saved;
  }

  pthread_mutex_unlock(&positional_io_mutex);
  return (ssize_t)num_written;
}

ssize_t
pwrite (int fd,
     const void *buf,
     size_t n,
     off_t off)
{
  return _pwrite_r (_REENT, fd, buf, n, off);
}

ssize_t
_pread_r (struct _reent *rptr,
     int fd,
     void *buf,
     size_t n,
     off_t off)
{
  off_t cur_pos;
  _READ_WRITE_RETURN_TYPE num_read;

  pthread_mutex_lock(&positional_io_mutex);

  if ((cur_pos = _lseek_r (rptr, fd, 0, SEEK_CUR)) == (off_t)-1)
  {
    pthread_mutex_unlock(&positional_io_mutex);
    return -1;
  }

  if (_lseek_r (rptr, fd, off, SEEK_SET) == (off_t)-1)
  {
    int saved = errno;
    (void)_lseek_r (rptr, fd, cur_pos, SEEK_SET);
    errno = saved;
    pthread_mutex_unlock(&positional_io_mutex);
    return -1;
  }

  num_read = _read_r (rptr, fd, buf, n);
  {
    int saved = errno;
    (void)_lseek_r (rptr, fd, cur_pos, SEEK_SET);
    errno = saved;
  }

  pthread_mutex_unlock(&positional_io_mutex);
  return (ssize_t)num_read;
}

ssize_t
pread (int fd,
     void *buf,
     size_t n,
     off_t off)
{
  return _pread_r (_REENT, fd, buf, n, off);
}
