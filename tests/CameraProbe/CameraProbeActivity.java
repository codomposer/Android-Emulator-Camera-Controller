package dev.imagecamera.probe;

import android.app.Activity;
import android.graphics.ImageFormat;
import android.graphics.SurfaceTexture;
import android.hardware.Camera;
import android.os.Bundle;
import android.util.Log;
import android.view.TextureView;

@SuppressWarnings("deprecation")
public final class CameraProbeActivity extends Activity implements TextureView.SurfaceTextureListener {
    private static final String TAG = "ImageCameraProbe";
    private Camera camera;
    private String facing;
    private String token;

    @Override
    public void onCreate(Bundle state) {
        super.onCreate(state);
        facing = getIntent().getStringExtra("facing");
        token = getIntent().getStringExtra("token");
        TextureView preview = new TextureView(this);
        preview.setSurfaceTextureListener(this);
        setContentView(preview);
    }

    @Override
    public void onSurfaceTextureAvailable(SurfaceTexture surface, int width, int height) {
        int requestedFacing = "front".equals(facing) ? Camera.CameraInfo.CAMERA_FACING_FRONT
                : Camera.CameraInfo.CAMERA_FACING_BACK;
        try {
            for (int id = 0; id < Camera.getNumberOfCameras(); id++) {
                Camera.CameraInfo info = new Camera.CameraInfo();
                Camera.getCameraInfo(id, info);
                if (info.facing == requestedFacing) {
                    camera = Camera.open(id);
                    break;
                }
            }
            if (camera == null)
                throw new IllegalStateException("Requested camera is unavailable.");

            Camera.Parameters parameters = camera.getParameters();
            parameters.setPreviewFormat(ImageFormat.NV21);
            camera.setParameters(parameters);
            Camera.Size size = camera.getParameters().getPreviewSize();
            boolean scene = getIntent().getBooleanExtra("scene", false);
            camera.setPreviewTexture(surface);
            camera.setPreviewCallback(new Camera.PreviewCallback() {
                private int frames;

                @Override
                public void onPreviewFrame(byte[] data, Camera source) {
                    if (scene) {
                        if (++frames % 8 == 0)
                            logPosterSamples(data, size, frames);
                        return;
                    }
                    if (++frames < 12)
                        return;

                    source.setPreviewCallback(null);
                    int chroma = size.width * size.height
                            + (size.height / 4) * size.width + (size.width / 2 & ~1);
                    int v = data[chroma] & 0xff;
                    int u = data[chroma + 1] & 0xff;
                    String color = v > u + 50 ? "red" : u > v + 50 ? "blue" : "unknown";
                    Log.i(TAG, token + " " + facing + " " + color + " (U=" + u + ", V=" + v + ")");
                    finish();
                }
            });
            camera.startPreview();
        } catch (Exception exception) {
            Log.e(TAG, token + " " + facing + " error", exception);
            finish();
        }
    }

    private void logPosterSamples(byte[] data, Camera.Size size, int frame) {
        int count = 0;
        long horizontalSum = 0;
        int chromaStart = size.width * size.height;
        // Sample magenta pixels on a grid. The synthetic wall image is solid magenta.
        for (int y = 0; y < size.height / 2; y += 3) {
            for (int x = 0; x < size.width; x += 6) {
                int chroma = chromaStart + y * size.width + x;
                if ((data[chroma] & 0xff) > 160 && (data[chroma + 1] & 0xff) > 155) {
                    count++;
                    horizontalSum += x;
                }
            }
        }
        long centerX = count == 0 ? 0 : horizontalSum / count;
        Log.i(TAG, token + " poster=" + frame + "," + count + "," + centerX);
    }

    @Override
    public boolean onSurfaceTextureDestroyed(SurfaceTexture surface) {
        if (camera != null) {
            camera.release();
            camera = null;
        }
        return true;
    }

    @Override public void onSurfaceTextureSizeChanged(SurfaceTexture surface, int width, int height) {}
    @Override public void onSurfaceTextureUpdated(SurfaceTexture surface) {}
}
