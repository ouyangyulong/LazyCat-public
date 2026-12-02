namespace LazyCat.Controls;

// Native surfaces translate events only. Gesture timing and navigation belong
// to MainWindow's shared reading input route.
public enum ReadingPointerPhase { Pressed, Moved, Released, Canceled }
