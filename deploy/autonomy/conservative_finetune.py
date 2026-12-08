from ultralytics import YOLO
if __name__ == '__main__':
    YOLO('D:/YRT/models/lower_leg/best-public.pt').train(data='D:/YRT/datasets/densepose-coco/yolo-lower-leg/dataset.yaml', imgsz=640, epochs=15, batch=8, workers=4, device=0, optimizer='AdamW', lr0=0.00005, lrf=0.2, warmup_epochs=0, mosaic=0.3, close_mosaic=5, copy_paste=0.0, patience=7, project='D:/YRT/models/lower_leg/runs', name='conservative', exist_ok=False, save=True, plots=False)
